using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using FMOD.Studio;
using Keen.VRage.Audio;
using Keen.VRage.Audio.EngineComponents;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.GameSystems.Audio;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2PulseScan;

internal static class ScanAudio
{
	private static readonly ConcurrentQueue<(string Path, float Volume, float Pitch)> Queue = new ConcurrentQueue<(string, float, float)>();

	private static readonly Dictionary<string, AudioEvent?> Resolved = new Dictionary<string, AudioEvent?>();

	private static IFmodAudioPlayer _player;

	private static bool _playerLogged;

	private static bool _catalogLogged;

	private static List<AudioEvent> _audition;

	private static int _auditionIndex = -1;

	private static EventInstance _auditionPlaying;

	public static void Play(string path, float volume = 1f, float pitch = 1f)
	{
		if (!string.IsNullOrWhiteSpace(path) && !(Tuning.SoundVolume <= 0f) && Queue.Count <= 32)
		{
			Queue.Enqueue((path.Trim(), volume * Tuning.SoundVolume, pitch));
		}
	}

	public static void Flush()
	{
		if (Queue.IsEmpty)
		{
			return;
		}
		IFmodAudioPlayer fmodAudioPlayer = Player();
		(string, float, float) result;
		while (Queue.TryDequeue(out result))
		{
			if (fmodAudioPlayer == null)
			{
				continue;
			}
			AudioEvent? audioEvent = Resolve(result.Item1);
			if (!audioEvent.HasValue)
			{
				continue;
			}
			try
			{
				EventInstance eventInstance = fmodAudioPlayer.PlayFmod(audioEvent.Value, Math.Clamp(result.Item2, 0f, 2f));
				if (Math.Abs(result.Item3 - 1f) > 0.001f)
				{
					eventInstance.setPitch(Math.Clamp(result.Item3, 0.25f, 4f));
				}
			}
			catch (Exception ex)
			{
				Log.Write("Sound '" + result.Item1 + "' failed: " + ex.Message);
				Resolved[result.Item1] = null;
			}
		}
	}

	public static string AuditionNext(out int index, out int count)
	{
		index = (count = 0);
		try
		{
			if (_audition == null)
			{
				IFmodAudioPlayer fmodAudioPlayer = Player();
				IAudioManager val = (IAudioManager)((fmodAudioPlayer is IAudioManager) ? fmodAudioPlayer : null);
				if (val == null)
				{
					return null;
				}
				_audition = new List<AudioEvent>();
				foreach (AudioEvent audioEvent2 in val.AudioEvents)
				{
					if (audioEvent2.Path.StartsWith("event:/UI/", StringComparison.OrdinalIgnoreCase))
					{
						_audition.Add(audioEvent2);
					}
				}
				_audition.Sort((AudioEvent a, AudioEvent b) => string.CompareOrdinal(a.Path, b.Path));
				Log.Write($"Sound audition: {_audition.Count} UI events");
			}
			if (_audition.Count == 0)
			{
				return null;
			}
			_auditionIndex = (_auditionIndex + 1) % _audition.Count;
			AudioEvent audioEvent = _audition[_auditionIndex];
			index = _auditionIndex + 1;
			count = _audition.Count;
			Log.Write($"Sound audition {index}/{count}: {audioEvent.Path}");
			if (_auditionPlaying.isValid())
			{
				_auditionPlaying.stop(STOP_MODE.IMMEDIATE);
			}
			_auditionPlaying = _player.PlayFmod(audioEvent, Math.Max(0.2f, Tuning.SoundVolume));
			return audioEvent.Path;
		}
		catch (Exception ex)
		{
			Log.Write("Sound audition failed: " + ex.Message);
			return null;
		}
	}

	private static IFmodAudioPlayer Player()
	{
		if (_player != null)
		{
			return _player;
		}
		Entity entity = Singleton<VRageCore>.Instance?.Engine;
		if (entity == null)
		{
			return null;
		}
		try
		{
			_player = entity.Single<IFmodAudioPlayer>();
		}
		catch
		{
		}
		if (_player == null)
		{
			try
			{
				_player = entity.Single<AudioEngineComponent>();
			}
			catch
			{
			}
		}
		if (!_playerLogged)
		{
			_playerLogged = true;
			Log.Write((_player != null) ? ("Audio player found (" + _player.GetType().Name + ")") : "Audio player NOT found - no scan sounds");
		}
		return _player;
	}

	private static AudioEvent? Resolve(string path)
	{
		if (Resolved.TryGetValue(path, out var value))
		{
			return value;
		}
		AudioEvent? audioEvent = null;
		try
		{
			IFmodAudioPlayer player = _player;
			IAudioManager val = (IAudioManager)((player is IAudioManager) ? player : null);
			if (val != null)
			{
				foreach (AudioEvent audioEvent2 in val.AudioEvents)
				{
					if (string.Equals(audioEvent2.Path, path, StringComparison.OrdinalIgnoreCase))
					{
						audioEvent = audioEvent2;
						break;
					}
				}
				if (!_catalogLogged)
				{
					_catalogLogged = true;
					Log.Write($"Audio catalog: {val.AudioEvents.Length} events loaded");
				}
			}
			else
			{
				audioEvent = new AudioEvent(path, isVanilla: true);
			}
		}
		catch (Exception ex)
		{
			Log.Write("Audio catalog lookup failed for '" + path + "': " + ex.Message);
			audioEvent = new AudioEvent(path, isVanilla: true);
		}
		Log.Write(audioEvent.HasValue ? ("Sound ready: " + path) : ("Sound NOT in loaded banks, skipped: " + path));
		Resolved[path] = audioEvent;
		return audioEvent;
	}
}
