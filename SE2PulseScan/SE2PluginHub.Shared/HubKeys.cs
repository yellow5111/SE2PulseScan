using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Keen.VRage.Core.Input;

namespace SE2PluginHub.Shared;

internal static class HubKeys
{
	private static readonly object Lock = new object();

	private static Dictionary<string, string>? _overrides;

	private static readonly SortedDictionary<string, string> Resolved = new SortedDictionary<string, string>(StringComparer.Ordinal);

	private static string Folder => Path.GetDirectoryName(typeof(HubKeys).Assembly.Location) ?? AppContext.BaseDirectory;

	public static DigitalInput Get(string id, string defaultInput)
	{
		string text = Resolve(id, defaultInput);
		if (TryDigital(text, out var input))
		{
			return input;
		}
		Note(id, text + " is not a valid key - using " + defaultInput);
		if (!TryDigital(defaultInput, out input))
		{
			return default;
		}
		return input;
	}

	public static int GetVirtualKey(string id, string defaultInput)
	{
		string text = Resolve(id, defaultInput);
		InputId? inputId = (text.StartsWith("Keyboard::", StringComparison.Ordinal) ? KeyboardInputs.TryGetInputFromName(text) : ((InputId?)null));
		if (inputId.HasValue)
		{
			return inputId.GetValueOrDefault().Index;
		}
		Note(id, text + " is not a keyboard key - using " + defaultInput);
		return KeyboardInputs.TryGetInputFromName(defaultInput)?.Index ?? 0;
	}

	public static string Label(string id, string defaultInput)
	{
		string text = Resolve(id, defaultInput);
		int num = text.IndexOf("::", StringComparison.Ordinal);
		string text2 = ((num < 0) ? text : text.Substring(num + 2));
		if (!text.StartsWith("Mouse::", StringComparison.Ordinal))
		{
			return text2;
		}
		return text2 + " mouse";
	}

	public static int Port(string id, int defaultPort)
	{
		if (!int.TryParse(Resolve("port:" + id, defaultPort.ToString()), out var result) || result <= 1024 || result >= 65536)
		{
			return defaultPort;
		}
		return result;
	}

	public static void ReportUrl(string id, string url)
	{
		try
		{
			File.WriteAllText(Path.Combine(Folder, id + ".url"), url);
		}
		catch
		{
		}
	}

	private static bool TryDigital(string name, out DigitalInput input)
	{
		input = default;
		InputId? inputId = (name.StartsWith("Mouse::", StringComparison.Ordinal) ? MouseInputs.TryGetInputFromName(name) : KeyboardInputs.TryGetInputFromName(name));
		if (inputId.HasValue)
		{
			InputId valueOrDefault = inputId.GetValueOrDefault();
			if (valueOrDefault.Type == InputType.Digital)
			{
				input = new DigitalInput(valueOrDefault);
				return true;
			}
		}
		return false;
	}

	private static string Resolve(string id, string defaultInput)
	{
		lock (Lock)
		{
			if (_overrides == null)
			{
				_overrides = Load();
			}
			string text = ((_overrides.TryGetValue(id, out string value) && value.Length > 0) ? value : defaultInput);
			if (!Resolved.TryGetValue(id, out string value2) || value2 != text)
			{
				Resolved[id] = text;
				WriteLog();
			}
			return text;
		}
	}

	private static Dictionary<string, string> Load()
	{
		Dictionary<string, string> dictionary = new Dictionary<string, string>(StringComparer.Ordinal);
		try
		{
			string path = Path.Combine(Folder, "keybinds.json");
			if (!File.Exists(path))
			{
				return dictionary;
			}
			using JsonDocument jsonDocument = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions
			{
				AllowTrailingCommas = true,
				CommentHandling = JsonCommentHandling.Skip
			});
			foreach (JsonProperty item in jsonDocument.RootElement.EnumerateObject())
			{
				JsonElement value;
				if (item.Value.ValueKind == JsonValueKind.String)
				{
					dictionary[item.Name] = item.Value.GetString();
				}
				else if (item.Value.ValueKind == JsonValueKind.Object && item.Value.TryGetProperty("input", out value) && value.ValueKind == JsonValueKind.String)
				{
					dictionary[item.Name] = value.GetString();
				}
			}
		}
		catch (Exception ex)
		{
			Resolved["(error)"] = "keybinds.json unreadable, using defaults: " + ex.Message;
		}
		return dictionary;
	}

	private static void Note(string id, string message)
	{
		lock (Lock)
		{
			Resolved[id] = message;
			WriteLog();
		}
	}

	private static void WriteLog()
	{
		try
		{
			File.WriteAllLines(Path.Combine(Folder, "keybinds.log"), Resolved.Select((KeyValuePair<string, string> kv) => kv.Key + " = " + kv.Value));
		}
		catch
		{
		}
	}
}
