using SE2Core;

namespace SE2PulseScan.Game;

[FeatureDeclarations]
internal static class Hooks
{
	public static Feature Scan;

	public static Feature MenuBackdrop;

	public static Feature HideVanillaMarkers;

	public static void Declare()
	{
		Scan = Feature.Define("Pulse scan", ScanHooks.Declare);
		MenuBackdrop = Feature.Define("Ore menu backdrop", OreRadial.DeclareBackdrop, Scan);
		HideVanillaMarkers = Feature.Define("Hide vanilla ore markers", ScanHooks.DeclareHideVanilla, Scan);
	}

	public static void Tick()
	{
	}
}
