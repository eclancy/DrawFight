using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Godot;

/// <summary>
/// The saved game - who is unlocked, which achievements are done, how far each story has got -
/// read and written through here. Played online, every copy plays on the host's (NetSession):
/// each one reads the host's files from memory instead of its own, and writes go back into that
/// memory, never to disk, so nobody's save is touched by playing on someone else's.
/// </summary>
public static class SaveFiles
{
	/// <summary>The host's files by path while playing online, or null.</summary>
	static Dictionary<string, string> shared;

	public static bool Shared => shared != null;

	/// <summary>The files a session shares: everything that decides what can be picked or played.</summary>
	public static readonly string[] SessionFiles = { "user://unlocks.cfg", "user://achievements.cfg", "user://story.cfg" };

	public static ConfigFile Load(string path)
	{
		var config = new ConfigFile();
		if (shared == null) config.Load(path);
		// Only ever text this copy wrote: the host's went through Clean.
		else if (shared.TryGetValue(path, out string text) && text != "") config.Parse(text);
		return config;
	}

	public static void Save(ConfigFile config, string path)
	{
		if (shared == null) config.Save(path);
		else shared[path] = config.EncodeToText();
	}

	/// <summary>This computer's own copy of a file, to share as the host.</summary>
	public static string Own(string path) => FileAccess.FileExists(path) ? FileAccess.GetFileAsString(path) : "";

	public static void Share(Dictionary<string, string> files)
	{
		shared = new Dictionary<string, string>();
		foreach (string path in SessionFiles)
			shared[path] = files.TryGetValue(path, out string text) ? Clean(text) : "";
		Reloaded();
	}

	static readonly Regex Word = new Regex("^[A-Za-z0-9_]{1,64}$");
	static readonly Regex QuotedList = new Regex("^\"[A-Za-z0-9_,.-]{0,512}\"$");

	/// <summary>
	/// The host's file rebuilt from nothing but true/false, whole numbers and lists of ids - all a
	/// save holds. Its text never reaches ConfigFile.Parse, which builds any Godot object the text
	/// names, scripts included: a doctored save from a stranger's copy ran code on every computer
	/// in the room.
	/// </summary>
	public static string Clean(string text)
	{
		var config = new ConfigFile();
		string section = null;
		foreach (string raw in text.Split('\n'))
		{
			string line = raw.Trim();
			if (line.StartsWith('[') && line.EndsWith(']'))
			{
				section = line.Substring(1, line.Length - 2);
				if (!Word.IsMatch(section)) section = null;
				continue;
			}
			int equals = line.IndexOf('=');
			if (section == null || equals < 1) continue;
			string key = line.Substring(0, equals);
			string value = line.Substring(equals + 1);
			if (!Word.IsMatch(key)) continue;
			if (value == "true" || value == "false") config.SetValue(section, key, value == "true");
			else if (int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int number)) config.SetValue(section, key, number);
			else if (QuotedList.IsMatch(value)) config.SetValue(section, key, value.Substring(1, value.Length - 2));
		}
		return config.EncodeToText();
	}

	public static void Unshare()
	{
		shared = null;
		Reloaded();
	}

	/// <summary>Everything that keeps a file in memory reads it afresh.</summary>
	static void Reloaded()
	{
		Unlocks.Reload();
		Achievements.Reload();
	}
}
