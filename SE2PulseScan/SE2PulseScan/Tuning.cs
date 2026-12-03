using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using SE2Core;

namespace SE2PulseScan;

internal static class Tuning
{
	public static float ChargeSeconds = 1.6f;

	public static float MinRange = 40f;

	public static float MaxRange = 300f;

	public static float CooldownSeconds = 1f;

	public static float WaveSpeed = 90f;

	public static float WaveMaxSeconds = 4f;

	public static float WaveDirections = 128f;

	public static float WaveSampleStep = 2f;

	public static float WaveEchoes = 3f;

	public static float WaveEchoSpacing = 5f;

	public static float WaveBandWidth = 0.8f;

	public static float WaveGlowWidth = 3f;

	public static float LightHover = 0.4f;

	public static float GroundedHeight = 2.5f;

	public static float RevealSeconds = 12f;

	public static float HideOreDetectorMarkers = 0f;

	public static float OutlineGlowDistance = 120f;

	public static float MarkDwellSeconds = 0.7f;

	public static float MaxReveals = 30f;

	public static float OutlineMaxCells = 200000f;

	public static float OutlineMaxEdges = 3000f;

	public static float OutlineContentThreshold = 100f;

	public static float ShipRangeMultiplier = 4f;

	public static float ShipChargeMultiplier = 1.5f;

	public static float SoundVolume = 0.8f;

	public static string SoundChargeTick = "event:/UI/HudMouseOver";

	public static string SoundCharged = "event:/UI/HudClick";

	public static string SoundRelease = "event:/UI/ColorTool_menu_appear";

	public static string SoundPing = "event:/UI/Loot_rare_item";

	public static string SoundNothing = "event:/UI/HudUnable";

	public static string SoundMarked = "event:/UI/HudClick";

	public static string SoundAuditionKey = "";

	private static readonly FieldInfo[] Fields = Array.FindAll(typeof(Tuning).GetFields(BindingFlags.Static | BindingFlags.Public), (FieldInfo f) => f.FieldType == typeof(float) || f.FieldType == typeof(string));

	private static readonly string CfgPath = Path.Combine(Path.GetDirectoryName(typeof(Tuning).Assembly.Location) ?? ".", "SE2PulseScan.cfg");

	private static DateTime _lastWrite;

	private static DateTime _nextCheck;

	public static void Poll()
	{
		DateTime utcNow = DateTime.UtcNow;
		if (utcNow < _nextCheck)
		{
			return;
		}
		_nextCheck = utcNow.AddSeconds(1.0);
		try
		{
			if (!File.Exists(CfgPath))
			{
				WriteDefaults();
				_lastWrite = File.GetLastWriteTimeUtc(CfgPath);
				return;
			}
			DateTime lastWriteTimeUtc = File.GetLastWriteTimeUtc(CfgPath);
			if (lastWriteTimeUtc == _lastWrite)
			{
				return;
			}
			_lastWrite = lastWriteTimeUtc;
			HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			string[] array = File.ReadAllLines(CfgPath);
			foreach (string obj in array)
			{
				string text = obj.Split('#')[0].Trim();
				int num = text.IndexOf('=');
				if (num <= 0)
				{
					continue;
				}
				string key = text.Substring(0, num).Trim();
				string text2 = text.Substring(num + 1).Trim();
				FieldInfo fieldInfo = Array.Find(Fields, (FieldInfo x) => x.Name.Equals(key, StringComparison.OrdinalIgnoreCase));
				if (!(fieldInfo == null))
				{
					seen.Add(fieldInfo.Name);
					float result;
					if (fieldInfo.FieldType == typeof(string))
					{
						fieldInfo.SetValue(null, text2);
					}
					else if (float.TryParse(text2, NumberStyles.Float, CultureInfo.InvariantCulture, out result))
					{
						fieldInfo.SetValue(null, result);
					}
				}
			}
			FieldInfo[] array2 = Array.FindAll(Fields, (FieldInfo f) => !seen.Contains(f.Name));
			if (array2.Length != 0)
			{
				File.AppendAllLines(CfgPath, Array.ConvertAll(array2, (FieldInfo f) => f.Name + " = " + Format(f)));
				_lastWrite = File.GetLastWriteTimeUtc(CfgPath);
			}
			Log.Write("Tuning loaded: " + string.Join(", ", Array.ConvertAll(Fields, (FieldInfo f) => f.Name + "=" + Format(f))));
		}
		catch (Exception ex)
		{
			Log.Write("Tuning reload failed: " + ex.Message);
		}
	}

	public static string ShortLabel(string hubLabel)
	{
		return hubLabel switch
		{
			"Middle mouse" => "MMB", 
			"Button4 mouse" => "MOUSE 4", 
			"Button5 mouse" => "MOUSE 5", 
			_ => hubLabel.ToUpperInvariant(), 
		};
	}

	private static string Format(FieldInfo f)
	{
		if (!(f.GetValue(null) is float num))
		{
			return f.GetValue(null)?.ToString();
		}
		return num.ToString(CultureInfo.InvariantCulture);
	}

	private static void WriteDefaults()
	{
		using StreamWriter streamWriter = new StreamWriter(CfgPath);
		streamWriter.WriteLine("# SE2PulseScan tuning - edit while the game runs, saved changes apply within a second.");
		FieldInfo[] fields = Fields;
		foreach (FieldInfo fieldInfo in fields)
		{
			streamWriter.WriteLine(fieldInfo.Name + " = " + Format(fieldInfo));
		}
	}
}
