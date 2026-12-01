using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace SE2Core;

internal static class References
{
	internal sealed record Broken(string Member, List<MethodBase> UsedIn);

	internal static string Stats = "not run";

	internal static List<Broken> Check()
	{
		List<Broken> list = new List<Broken>();
		Assembly assembly = typeof(References).Assembly;
		Module manifestModule = assembly.ManifestModule;
		string location = assembly.Location;
		if (string.IsNullOrEmpty(location) || !File.Exists(location))
		{
			Stats = "skipped: plugin file not found";
			return list;
		}
		Dictionary<int, string> dictionary = new Dictionary<int, string>();
		int num = 0;
		int num2 = 0;
		int num3 = 0;
		using (PEReader peReader = new PEReader(File.OpenRead(location)))
		{
			MetadataReader metadataReader = peReader.GetMetadataReader();
			foreach (TypeReferenceHandle typeReference in metadataReader.TypeReferences)
			{
				if (IsGameAssembly(metadataReader, metadataReader.GetTypeReference(typeReference).ResolutionScope))
				{
					int token = MetadataTokens.GetToken(typeReference);
					num++;
					try
					{
						manifestModule.ResolveType(token);
					}
					catch (Exception ex) when (IsMissing(ex))
					{
						dictionary[token] = TypeName(metadataReader, typeReference);
					}
					catch (ArgumentException)
					{
						num3++;
					}
				}
			}
			foreach (MemberReferenceHandle memberReference2 in metadataReader.MemberReferences)
			{
				MemberReference memberReference = metadataReader.GetMemberReference(memberReference2);
				if (memberReference.Parent.Kind != HandleKind.TypeReference)
				{
					continue;
				}
				TypeReferenceHandle typeReferenceHandle = (TypeReferenceHandle)memberReference.Parent;
				if (!IsGameAssembly(metadataReader, metadataReader.GetTypeReference(typeReferenceHandle).ResolutionScope))
				{
					continue;
				}
				int token2 = MetadataTokens.GetToken(memberReference2);
				num2++;
				try
				{
					manifestModule.ResolveMember(token2);
				}
				catch (Exception ex3) when (IsMissing(ex3))
				{
					dictionary[token2] = TypeName(metadataReader, typeReferenceHandle) + "." + metadataReader.GetString(memberReference.Name);
				}
				catch (ArgumentException)
				{
					string text = metadataReader.GetString(memberReference.Name);
					if (memberReference.GetKind() == MemberReferenceKind.Field || !MethodNameExists(manifestModule, typeReferenceHandle, text))
					{
						dictionary[token2] = TypeName(metadataReader, typeReferenceHandle) + "." + text;
					}
					else
					{
						num3++;
					}
				}
			}
		}
		Stats = $"checked {num} game types and {num2} game members, {dictionary.Count} changed ({num3} not checkable standalone)";
		if (dictionary.Count == 0)
		{
			return list;
		}
		Dictionary<int, List<MethodBase>> dictionary2 = dictionary.Keys.ToDictionary((int t) => t, (int _) => new List<MethodBase>());
		Type[] array;
		try
		{
			array = assembly.GetTypes();
		}
		catch (ReflectionTypeLoadException ex5)
		{
			array = ex5.Types.Where((Type t) => t != null).ToArray();
		}
		Type[] array2 = array;
		int key;
		for (key = 0; key < array2.Length; key++)
		{
			Type type = array2[key];
			IEnumerable<MethodBase> enumerable;
			try
			{
				enumerable = type.GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).Cast<MethodBase>().Concat(type.GetConstructors(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
					.ToList();
			}
			catch
			{
				continue;
			}
			foreach (MethodBase item in enumerable)
			{
				byte[] array3;
				try
				{
					array3 = item.GetMethodBody()?.GetILAsByteArray();
				}
				catch
				{
					continue;
				}
				if (array3 == null)
				{
					continue;
				}
				foreach (int key3 in dictionary.Keys)
				{
					if (ContainsToken(array3, key3))
					{
						dictionary2[key3].Add(item);
					}
				}
			}
		}
		foreach (KeyValuePair<int, string> item2 in dictionary)
		{
			item2.Deconstruct(out key, out var value);
			int key2 = key;
			string member = value;
			list.Add(new Broken(member, dictionary2[key2]));
		}
		return list;
	}

	private static bool MethodNameExists(Module module, TypeReferenceHandle parent, string name)
	{
		try
		{
			Type type = module.ResolveType(MetadataTokens.GetToken(parent));
			return (name == ".ctor") ? (type.GetConstructors(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).Length != 0) : type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).Any((MethodInfo m) => m.Name == name);
		}
		catch
		{
			return false;
		}
	}

	private static bool IsMissing(Exception ex)
	{
		bool flag = ((ex is MissingMemberException || ex is TypeLoadException || ex is FileNotFoundException || ex is BadImageFormatException) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			Exception innerException = ex.InnerException;
			bool flag3 = ((innerException is MissingMemberException || innerException is TypeLoadException) ? true : false);
			flag2 = flag3;
		}
		return flag2;
	}

	private static bool IsGameAssembly(MetadataReader md, EntityHandle scope)
	{
		while (scope.Kind == HandleKind.TypeReference)
		{
			scope = md.GetTypeReference((TypeReferenceHandle)scope).ResolutionScope;
		}
		if (scope.Kind != HandleKind.AssemblyReference)
		{
			return false;
		}
		string text = md.GetString(md.GetAssemblyReference((AssemblyReferenceHandle)scope).Name);
		if (!text.StartsWith("VRage", StringComparison.Ordinal) && !text.StartsWith("Game2", StringComparison.Ordinal) && !text.StartsWith("Keen", StringComparison.Ordinal))
		{
			return text == "SpaceEngineers2";
		}
		return true;
	}

	private static string TypeName(MetadataReader md, TypeReferenceHandle h)
	{
		TypeReference typeReference = md.GetTypeReference(h);
		string text = md.GetString(typeReference.Name);
		if (typeReference.ResolutionScope.Kind == HandleKind.TypeReference)
		{
			return TypeName(md, (TypeReferenceHandle)typeReference.ResolutionScope) + "." + text;
		}
		return text;
	}

	private static bool ContainsToken(byte[] il, int token)
	{
		byte b = (byte)token;
		byte b2 = (byte)(token >> 8);
		byte b3 = (byte)(token >> 16);
		byte b4 = (byte)(token >> 24);
		for (int i = 0; i + 3 < il.Length; i++)
		{
			if (il[i] == b && il[i + 1] == b2 && il[i + 2] == b3 && il[i + 3] == b4)
			{
				return true;
			}
		}
		return false;
	}
}
