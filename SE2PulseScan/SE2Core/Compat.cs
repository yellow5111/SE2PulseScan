using System.Text;

namespace SE2Core;

public static class Compat
{
	public const string CoreVersion = "1.3.0";

	public static string RunOffline()
	{
		Feature.Offline = true;
		Feature.DeclareAndCheck();
		StringBuilder stringBuilder = new StringBuilder();
		StringBuilder stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder3 = stringBuilder2;
		StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(18, 3, stringBuilder2);
		handler.AppendLiteral("GAME|");
		handler.AppendFormatted(GameVersion.Running);
		handler.AppendLiteral("|built ");
		handler.AppendFormatted(GameVersion.BuiltAgainst);
		handler.AppendLiteral("|core ");
		handler.AppendFormatted("1.3.0");
		stringBuilder3.AppendLine(ref handler);
		foreach (Feature item in Feature.All)
		{
			stringBuilder.AppendLine(item.Passes ? ("OK|" + item.Name) : ("OFF|" + item.Name + "|" + item.Report()));
		}
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder4 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(5, 1, stringBuilder2);
		handler.AppendLiteral("REFS|");
		handler.AppendFormatted(References.Stats);
		stringBuilder4.AppendLine(ref handler);
		foreach (string item2 in Feature.Unattributed)
		{
			stringBuilder2 = stringBuilder;
			StringBuilder stringBuilder5 = stringBuilder2;
			handler = new StringBuilder.AppendInterpolatedStringHandler(65, 1, stringBuilder2);
			handler.AppendLiteral("WARN|");
			handler.AppendFormatted(item2);
			handler.AppendLiteral("|changed in this build, used by code outside any one feature");
			stringBuilder5.AppendLine(ref handler);
		}
		if (Feature.All.Count == 0)
		{
			stringBuilder.AppendLine("NOFEATURES|no [FeatureDeclarations] found");
		}
		return stringBuilder.ToString();
	}
}
