using System;

namespace SE2PrototypePack;

// One slot shared by every pack plugin (separate assemblies, same AppDomain) so only one
// mouse-grabbing mode runs at a time. The last mode switched on wins; the others yield.
internal static class ModeLock
{
	private const string Key = "SE2PrototypePack.ModeOwner";

	public static string? Owner => AppDomain.CurrentDomain.GetData(Key) as string;

	public static void Take(string id) => AppDomain.CurrentDomain.SetData(Key, id);

	public static void Release(string id)
	{
		if (Owner == id)
		{
			AppDomain.CurrentDomain.SetData(Key, null);
		}
	}

	public static bool HeldByOther(string id)
	{
		string? owner = Owner;
		return owner != null && owner != id;
	}
}
