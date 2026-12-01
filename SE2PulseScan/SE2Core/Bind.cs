using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace SE2Core;

internal static class Bind
{
	private const BindingFlags All = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

	public static IEnumerable<string> Names(string names)
	{
		return names.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
	}

	public static Type? Type(string names, out string? why)
	{
		foreach (string item in Names(names))
		{
			Type type = AccessTools.TypeByName(item);
			if ((object)type != null)
			{
				why = null;
				return type;
			}
		}
		why = "type " + names + " not found";
		return null;
	}

	public static MethodBase? Method(Type? type, string names, Type[]? args, Func<MethodBase, bool>? pick, out string? why)
	{
		if (type == null)
		{
			why = names + ": declaring type missing";
			return null;
		}
		foreach (string item in Names(names))
		{
			List<MethodBase> list = Candidates(type, item).ToList();
			if (args != null)
			{
				list = list.Where((MethodBase m) => (from p in m.GetParameters()
					select p.ParameterType).SequenceEqual(args)).ToList();
			}
			if (pick != null)
			{
				list = list.Where(pick).ToList();
			}
			if (list.Count == 1)
			{
				why = null;
				return list[0];
			}
			if (list.Count > 1)
			{
				why = $"{Short(type)}.{item} has {list.Count} overloads - pass args or pick";
				return null;
			}
		}
		why = Short(type) + "." + names + " not found";
		return null;
	}

	public static List<MethodBase> Methods(Type? type, string names, Func<MethodBase, bool>? pick)
	{
		if (type == null)
		{
			return new List<MethodBase>();
		}
		foreach (string item in Names(names))
		{
			List<MethodBase> list = (from m in Candidates(type, item)
				where pick == null || pick(m)
				select m).ToList();
			if (list.Count > 0)
			{
				return list;
			}
		}
		return new List<MethodBase>();
	}

	public static FieldInfo? Field(Type? type, string names, out string? why)
	{
		if (type == null)
		{
			why = names + ": declaring type missing";
			return null;
		}
		foreach (string item in Names(names))
		{
			FieldInfo fieldInfo = AccessTools.Field(type, item);
			if ((object)fieldInfo != null)
			{
				why = null;
				return fieldInfo;
			}
		}
		why = $"field {Short(type)}.{names} not found";
		return null;
	}

	public static PropertyInfo? Property(Type? type, string names, out string? why)
	{
		if (type == null)
		{
			why = names + ": declaring type missing";
			return null;
		}
		foreach (string item in Names(names))
		{
			PropertyInfo propertyInfo = AccessTools.Property(type, item);
			if ((object)propertyInfo != null)
			{
				why = null;
				return propertyInfo;
			}
		}
		why = $"property {Short(type)}.{names} not found";
		return null;
	}

	private static IEnumerable<MethodBase> Candidates(Type type, string name)
	{
		if (name == ".ctor")
		{
			return type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
		}
		Type type2 = type;
		while (type2 != null)
		{
			List<MethodInfo> list = (from m in type2.GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
				where m.Name == name
				select m).ToList();
			if (list.Count > 0)
			{
				return list;
			}
			type2 = type2.BaseType;
		}
		return Array.Empty<MethodBase>();
	}

	public static T? ReadAs<T>(object? instance, string names)
	{
		if (instance == null)
		{
			return default;
		}
		Type type = instance.GetType();
		foreach (string item in Names(names))
		{
			FieldInfo fieldInfo = AccessTools.Field(type, item);
			object value;
			if ((object)fieldInfo != null)
			{
				value = fieldInfo.GetValue(instance);
			}
			else
			{
				PropertyInfo propertyInfo = AccessTools.Property(type, item);
				if ((object)propertyInfo == null || propertyInfo.GetIndexParameters().Length != 0)
				{
					continue;
				}
				value = propertyInfo.GetValue(instance);
			}
			return Unwrap<T>(value);
		}
		return default;
	}

	private static T? Unwrap<T>(object? raw, int depth = 0)
	{
		if (raw is T)
		{
			return (T)raw;
		}
		if (raw == null || depth > 2)
		{
			return default;
		}
		Type type = raw.GetType();
		MethodInfo[] methods = type.GetMethods(BindingFlags.Static | BindingFlags.Public);
		foreach (MethodInfo methodInfo in methods)
		{
			string name = methodInfo.Name;
			bool flag = ((name == "op_Implicit" || name == "op_Explicit") ? true : false);
			if (flag && methodInfo.ReturnType == typeof(T) && methodInfo.GetParameters().Length == 1)
			{
				return (T)methodInfo.Invoke(null, new object[1] { raw });
			}
		}
		PropertyInfo[] properties = type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
		foreach (PropertyInfo propertyInfo in properties)
		{
			if (propertyInfo.GetIndexParameters().Length == 0 && (typeof(T).IsAssignableFrom(propertyInfo.PropertyType) || Nullable.GetUnderlyingType(propertyInfo.PropertyType) == typeof(T)))
			{
				return Unwrap<T>(propertyInfo.GetValue(raw), depth + 1);
			}
		}
		FieldInfo[] fields = type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
		foreach (FieldInfo fieldInfo in fields)
		{
			if (typeof(T).IsAssignableFrom(fieldInfo.FieldType) || Nullable.GetUnderlyingType(fieldInfo.FieldType) == typeof(T))
			{
				return Unwrap<T>(fieldInfo.GetValue(raw), depth + 1);
			}
		}
		return default;
	}

	public static string Short(Type? t)
	{
		if (!(t == null))
		{
			return t.Name;
		}
		return "?";
	}
}
