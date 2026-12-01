using System;
using System.Linq;
using System.Reflection;

namespace SE2Core;

internal static class GameVersion
{
	public static Version? BuiltAgainst { get; } = typeof(GameVersion).Assembly.GetReferencedAssemblies().FirstOrDefault((AssemblyName a) => a.Name == "VRage.Core")?.Version;

	public static Version? Running => (from a in AppDomain.CurrentDomain.GetAssemblies()
		select a.GetName()).FirstOrDefault((AssemblyName n) => n.Name == "VRage.Core")?.Version;

	public static bool IsNewerThanBuilt
	{
		get
		{
			if (Running != null && BuiltAgainst != null)
			{
				return Running > BuiltAgainst;
			}
			return false;
		}
	}

	public static string Describe()
	{
		if (!IsNewerThanBuilt)
		{
			return "game " + (Running?.ToString() ?? "?");
		}
		return $"built for game {BuiltAgainst}, running on newer {Running} (untested on this build)";
	}
}
