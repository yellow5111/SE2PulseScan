using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Keen.Game2.Client.GameSystems.CameraSystems;
using Keen.Game2.Client.GameSystems.GPS;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Client.WorldObjects.Character;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Tools;
using Keen.Game2.Client.WorldObjects.Tools;
using Keen.Game2.Client.WorldObjects.Voxels;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Tools;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Tools.Voxels;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Input;
using Keen.VRage.Core.Platform;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Input;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Queries;
using Keen.VRage.Render.Contracts;
using Keen.VRage.UI.EngineComponents;
using Keen.VRage.Voxels.Components;
using SE2Core;
using SE2PluginHub.Shared;

namespace SE2PulseScan;

internal static class ScanHooks
{
	private sealed class Wave
	{
		public bool Ground;

		public Vector3D Origin;

		public Vector3 Up;

		public Vector3 Right;

		public Vector3 Forward;

		public double Start;

		public float Range;

		public float Speed;

		public float Charge;

		public int Found;

		public bool Reported;

		public float Step;

		public Vector3D?[,] Samples;

		public bool[,] SampleVisible;

		public Vector3D?[] Front;

		public bool[] FrontVisible;

		public float Duration => Range / Speed;
	}

	private sealed class Reveal
	{
		public OreSurvey.Ore Ore;

		public double At;

		public VoxelOutline.Result Outline;

		public bool Pinged;

		public bool DepthKnown;

		public Vector3D? Surface;

		public float Depth;
	}

	private static readonly Stopwatch Clock = Stopwatch.StartNew();

	private static volatile bool _pulseHeld;

	private static volatile bool _drillReady;

	private static volatile string _filter;

	private static volatile bool _hasMarker;

	private static volatile bool _clearMarker;

	private static volatile Session _clientSession;

	private static volatile object _surveyPosition;

	private static readonly Dictionary<DigitalInput, bool> KeyWas = new Dictionary<DigitalInput, bool>();

	private static bool _charging;

	private static bool _fullSounded;

	private static double _chargeStart;

	private static double _cooldownUntil;

	private static double _lastFrame;

	private static double _nextTick;

	private static double _lastPing;

	private static float _charge;

	private static int _frame;

	private static Wave _wave;

	private static readonly Dictionary<OreDetectionId, Reveal> Reveals = new Dictionary<OreDetectionId, Reveal>();

	private static readonly List<OreDetectionId> Remove = new List<OreDetectionId>();

	private static readonly List<(OreSurvey.Ore Ore, double Distance)> Found = new List<(OreSurvey.Ore, double)>();

	private static string _toast;

	private static double _toastAt = -10.0;

	private static readonly HashSet<string> Logged = new HashSet<string>();

	private static readonly DigitalInput PulseKey = HubKeys.Get("pulse", "Mouse::Middle");

	private static readonly DigitalInput RadialKey = HubKeys.Get("radial", "Keyboard::R");

	private static readonly bool PulseIsMouse = HubKeys.Label("pulse", "Mouse::Middle").EndsWith(" mouse");

	private static readonly bool RadialIsMouse = HubKeys.Label("radial", "Keyboard::R").EndsWith(" mouse");

	private static readonly string PulseLabel = Tuning.ShortLabel(HubKeys.Label("pulse", "Mouse::Middle"));

	private static readonly string RadialLabel = Tuning.ShortLabel(HubKeys.Label("radial", "Keyboard::R"));

	private static readonly List<Vector3D?> RingA = new List<Vector3D?>();

	private static readonly List<Vector3D?> RingB = new List<Vector3D?>();

	private static readonly List<bool> VisA = new List<bool>();

	private static readonly List<bool> VisB = new List<bool>();

	private static Reveal _tracked;

	private static Reveal _aimCandidate;

	private static OreDetectionId? _noRemark;

	private static double _aimSince;

	private static bool _drillLast;

	private static Entity _shipChecked;

	private static bool _shipHasDrill;

	private static double _shipCheckedAt;

	private static double Now => Clock.Elapsed.TotalSeconds;

	internal static void Declare(Feature f)
	{
		f.Postfix(typeof(VRageCore), "Update", typeof(ScanHooks), "ClientFramePostfix");
		f.Prefix(typeof(Session), "Update", typeof(ScanHooks), "SessionUpdatePrefix");
		f.Prefix(typeof(GPSMarkerRenderSessionComponent), "DrawHUDMarkers", typeof(ScanHooks), "DrawPrefix");
		f.Postfix(typeof(GPSMarkerRenderSessionComponent), "DrawHUDMarkers", typeof(ScanHooks), "DrawPostfix");
		VoxelOutline.Declare(f);
		OreRadial.ClearMarker += () =>
		{
			_clearMarker = true;
		};
		OreRadial.Chosen += (string ore) =>
		{
			_filter = ore;
			Toast((ore == null) ? "SCANNING FOR ALL ORES" : ("SCANNING FOR " + ore.ToUpperInvariant()));
		};
	}

	internal static void DeclareHideVanilla(Feature f)
	{
		f.Prefix(typeof(OreDetectorLocalHUDComponent), "OnOreDetectionAdded", typeof(ScanHooks), "VanillaOreMarkerPrefix");
	}

	private static void Once(string key, string message)
	{
		bool flag;
		lock (Logged)
		{
			flag = Logged.Add(key);
		}
		if (flag)
		{
			Log.Write(message);
		}
	}

	private static void Toast(string text)
	{
		_toast = text;
		_toastAt = Now;
		Log.Write("Toast: " + text);
	}

	private static void ClientFramePostfix()
	{
		try
		{
			Tuning.Poll();
			ScanAudio.Flush();
			if (!(Singleton<VRageCore>.Instance?.Engine?.Scene?.UserObject is GameCoreScene gameCoreScene))
			{
				return;
			}
			Session session = (_clientSession = gameCoreScene.GameClientEntity()?.TryGet<WorldSessionComponent>()?.OwnedSession);
			if (session == null)
			{
				_pulseHeld = false;
				OreRadial.Release();
				return;
			}
			bool flag = false;
			try
			{
				flag = Singleton<VRageCore>.Instance.Engine.Single<IPlatformWindows>().Window.ShowCursor;
			}
			catch
			{
			}
			InputDeviceManager instance = Singleton<InputDeviceManager>.Instance;
			bool flag2 = (!flag || OreRadial.IsOpen) && SE2PrototypePack.ModeLock.Owner == null;
			bool flag3 = Pressed(flag2 ? instance : null, RadialKey, RadialIsMouse, out var held);
			bool drillReady = _drillReady;
			if (OreRadial.IsOpen && (!held || !drillReady))
			{
				OreRadial.Release();
			}
			else if ((flag3 & drillReady) && !_charging && !flag)
			{
				OreRadial.Open(session, _filter, _hasMarker);
			}
			Pressed((flag2 && !OreRadial.IsOpen) ? instance : null, PulseKey, PulseIsMouse, out var held2);
			_pulseHeld = held2;
			DigitalInput? digitalInput = ParseInput(Tuning.SoundAuditionKey, out var mouse);
			if (digitalInput.HasValue && Pressed(flag2 ? instance : null, digitalInput.Value, mouse, out var _))
			{
				string text = ScanAudio.AuditionNext(out var index, out var count);
				if (text != null)
				{
					Toast($"SOUND {index}/{count}:  {text}");
				}
			}
		}
		catch (Exception ex)
		{
			Once("frame", "Client frame error: " + ex);
		}
	}

	private static bool Pressed(InputDeviceManager devices, DigitalInput input, bool mouse, out bool held)
	{
		held = ((!mouse) ? devices?.Keyboard : devices?.Mouse)?.GetDigitalState(input) ?? false;
		KeyWas.TryGetValue(input, out var value);
		KeyWas[input] = held;
		if (held)
		{
			return !value;
		}
		return false;
	}

	private static DigitalInput? ParseInput(string name, out bool mouse)
	{
		mouse = false;
		if (string.IsNullOrWhiteSpace(name))
		{
			return null;
		}
		name = name.Trim();
		Type typeFromHandle = typeof(KeyboardInputs);
		if (name.StartsWith("Mouse.", StringComparison.OrdinalIgnoreCase))
		{
			mouse = true;
			typeFromHandle = typeof(MouseInputs);
			name = name.Substring(6);
		}
		object obj = typeFromHandle.GetField(name, BindingFlags.IgnoreCase | BindingFlags.Static | BindingFlags.Public)?.GetValue(null);
		if (!(obj is DigitalInput))
		{
			return null;
		}
		return (DigitalInput)obj;
	}

	private static void SessionUpdatePrefix(Session __instance)
	{
		if (__instance != _clientSession)
		{
			return;
		}
		try
		{
			Once("session", "Client session tick hook fired");
			OreSurvey.Instance.Tick(__instance, _surveyPosition as Vector3D?);
		}
		catch (Exception ex)
		{
			Once("sessionerr", "Ore survey tick error: " + ex);
		}
	}

	internal static bool VanillaOreMarkerPrefix()
	{
		if (Tuning.HideOreDetectorMarkers < 0.5f)
		{
			return true;
		}
		Once("vanillaore", "Vanilla ore detector marker suppressed (HideOreDetectorMarkers = 1)");
		return false;
	}

	private static bool DrawPrefix()
	{
		return !OreRadial.IsOpen;
	}

	private static void DrawPostfix(ClientPlayersSessionComponent ____players, RenderContracts ____renderContracts, UIEngineComponent ____uiEngineComponent, GPSMarkersSessionComponentDefinition ____definition)
	{
		double num = (_lastFrame = Now);
		_frame++;
		try
		{
			PlayerControllerComponent localPlayerController = ____players.LocalPlayerController;
			Entity entity = localPlayerController?.CameraSystem?.RenderCameraEntity;
			CameraComponent cameraComponent = entity?.TryGet<CameraComponent>();
			Entity entity2 = localPlayerController?.GetTopObservableEntity();
			Entity entity3 = entity2?.GetRoot();
			if (cameraComponent == null || entity3 == null)
			{
				_charging = false;
				_drillReady = false;
				return;
			}
			Once("draw", "Draw hook running");
			Vector3D position = entity3.Data.GetWorldTransform().Position;
			Vector3 up = Vector3.Normalize(Quaternion.GetUp(entity2.Data.GetWorldTransform().Orientation));
			_surveyPosition = position;
			bool flag = entity3.TryGet<CubeGridComponent>() != null;
			float num2 = (flag ? Math.Max(1f, Tuning.ShipRangeMultiplier) : 1f);
			float num3 = Math.Max(0.1f, Tuning.ChargeSeconds * (flag ? Math.Max(0.1f, Tuning.ShipChargeMultiplier) : 1f));
			bool flag2 = (_drillReady = HasDrill(localPlayerController, entity3, flag, num));
			if (!flag2 && _charging)
			{
				_charging = false;
				Log.Write("Charge cancelled: no drill");
			}
			string filter = _filter;
			bool pulseHeld = _pulseHeld;
			if ((pulseHeld & flag2) && !_charging && num >= _cooldownUntil && !OreRadial.IsOpen)
			{
				_charging = true;
				_fullSounded = false;
				_chargeStart = (_nextTick = num);
			}
			if (_charging)
			{
				_charge = Math.Clamp((float)((num - _chargeStart) / (double)num3), 0f, 1f);
				if (_charge < 1f && num >= _nextTick)
				{
					ScanAudio.Play(Tuning.SoundChargeTick, 0.35f, 0.6f * MathF.Pow(3.6666665f, _charge));
					_nextTick = num + 0.16 - 0.1 * (double)_charge;
				}
				else if (_charge >= 1f && !_fullSounded)
				{
					_fullSounded = true;
					ScanAudio.Play(Tuning.SoundCharged, 0.7f, 1.6f);
				}
				if (!pulseHeld)
				{
					_charging = false;
					bool grounded = !flag && IsGrounded(entity3, position, up);
					Fire(position, up, num2, filter, grounded, num);
					_cooldownUntil = num + (double)Tuning.CooldownSeconds;
				}
			}
			float range = Lerp(Tuning.MinRange, Tuning.MaxRange, _charge) * num2;
			UpdateReveals(num, entity3, up);
			if (_wave != null && !_wave.Reported && num - _wave.Start > (double)_wave.Duration)
			{
				_wave.Reported = true;
				if (_wave.Found == 0)
				{
					ScanAudio.Play(Tuning.SoundNothing, 0.5f);
					Toast((filter == null) ? "NO ORE IN RANGE" : ("NO " + filter.ToUpperInvariant() + " IN RANGE"));
				}
				else
				{
					Toast($"{_wave.Found} DEPOSIT{((_wave.Found == 1) ? "" : "S")} FOUND");
				}
			}
			if (_wave != null && num - _wave.Start > (double)_wave.Duration + 1.0)
			{
				_wave = null;
			}
			if (!____uiEngineComponent.ScreenManager.UIVisible)
			{
				return;
			}
			Font font = ____definition.Font;
			float outsideScreenFontSize = ____definition.OutsideScreenFontSize;
			float u = cameraComponent.ToScreenSpace(0.001f);
			Vector2 screen = new Vector2(cameraComponent.Resolution.X, cameraComponent.Resolution.Y);
			Vector3D position2 = entity.Data.GetWorldTransform().Position;
			if (OreRadial.IsOpen)
			{
				return;
			}
			using ScanRenderer.View v = new ScanRenderer.View(cameraComponent, ____renderContracts.GetUISystem(), font, outsideScreenFontSize, u, screen, position2);
			ScanRenderer.BeginFrame();
			Reveal reveal = UpdateAim(v, flag2 && !_charging, num);
			foreach (Reveal value in Reveals.Values)
			{
				if (value != _tracked)
				{
					DrawReveal(v, value, num, value == reveal);
				}
			}
			if (_tracked != null)
			{
				DrawTracked(v, _tracked, num, _tracked == reveal);
			}
			if (reveal != null && reveal != _tracked)
			{
				ScanRenderer.DrawMarkProgress(v, (float)((num - _aimSince) / (double)Math.Max(0.1f, Tuning.MarkDwellSeconds)), reveal.Ore.Kind);
			}
			if (_wave != null)
			{
				if (_wave.Ground)
				{
					DrawGroundWave(v, entity3, _wave, num);
				}
				else
				{
					DrawAirWave(v, _wave, num);
				}
			}
			if (_wave != null && num - _wave.Start < 0.7)
			{
				ScanRenderer.DrawReleaseFlash(v, (float)(num - _wave.Start) / 0.7f, _wave.Charge, _wave.Ground);
			}
			OreSurvey.OreKind kind = OreSurvey.Instance.KindByName(filter);
			if (_charging)
			{
				ScanRenderer.DrawChargeHud(v, _charge, range, kind, num);
			}
			else if (flag2 && !OreRadial.IsOpen)
			{
				float cooldown = ((Tuning.CooldownSeconds > 0f) ? ((float)Math.Clamp((_cooldownUntil - num) / (double)Tuning.CooldownSeconds, 0.0, 1.0)) : 0f);
				ScanRenderer.DrawIdleHint(v, cooldown, kind, flag, PulseLabel, RadialLabel);
			}
			if (_toast != null)
			{
				ScanRenderer.DrawToast(v, ____definition.RegualarFontSize, _toast, (float)(num - _toastAt));
			}
		}
		catch (Exception ex)
		{
			Once("drawerr", "Draw hook error: " + ex);
		}
	}

	private static void Fire(Vector3D origin, Vector3 up, float rangeMul, string filter, bool grounded, double now)
	{
		float charge = _charge;
		float num = Lerp(Tuning.MinRange, Tuning.MaxRange, charge) * rangeMul;
		float num2 = Math.Max(Tuning.WaveSpeed, num / Math.Max(0.5f, Tuning.WaveMaxSeconds));
		Basis(up, out var right, out var fwd);
		int num3 = Math.Clamp((int)Tuning.WaveDirections, 32, 256);
		float num4 = Math.Max(0.5f, Tuning.WaveSampleStep);
		int num5 = (int)(num / num4) + 2;
		_wave = new Wave
		{
			Ground = grounded,
			Origin = origin,
			Up = up,
			Right = right,
			Forward = fwd,
			Start = now,
			Range = num,
			Speed = num2,
			Charge = charge,
			Step = num4,
			Samples = (grounded ? new Vector3D?[num3, num5] : null),
			SampleVisible = (grounded ? new bool[num3, num5] : null),
			Front = new Vector3D?[num3],
			FrontVisible = Enumerable.Repeat(element: true, num3).ToArray()
		};
		ScanAudio.Play(Tuning.SoundRelease, 0.9f, 0.7f + 0.5f * (1f - charge));
		OreSurvey.Instance.Collect(origin, num, Found);
		int num6 = Math.Max(1, (int)Tuning.MaxReveals);
		int num7 = 0;
		foreach (var (ore, num8) in Found)
		{
			if (filter == null || string.Equals(ore.Name, filter, StringComparison.OrdinalIgnoreCase))
			{
				if (num7 >= num6)
				{
					break;
				}
				num7++;
				VoxelOutline.Result outline = ((Reveals.TryGetValue(ore.Id, out Reveal value) && value.Outline != null) ? value.Outline : VoxelOutline.Request(ore.Deposit.Bounds, ore.Deposit.Material.Index));
				if (_tracked == null || !_tracked.Ore.Id.Equals(ore.Id))
				{
					Reveals[ore.Id] = new Reveal
					{
						Ore = ore,
						At = now + num8 / (double)num2,
						Outline = outline
					};
				}
			}
		}
		_wave.Found = num7;
		Log.Write($"Pulse ({(grounded ? "ground" : "air")}): charge {charge:0.00}, range {num:0} m, filter {filter ?? "all"}, {Found.Count} deposits in range, {num7} revealed, {OreSurvey.Instance.Count} known");
	}

	private static void UpdateReveals(double now, Entity localRoot, Vector3 up)
	{
		Remove.Clear();
		foreach (KeyValuePair<OreDetectionId, Reveal> reveal in Reveals)
		{
			Reveal value = reveal.Value;
			double num = now - value.At;
			if (num > (double)Tuning.RevealSeconds)
			{
				Remove.Add(reveal.Key);
			}
			else
			{
				if (num < 0.0)
				{
					continue;
				}
				if (!value.Pinged)
				{
					value.Pinged = true;
					if (now - _lastPing > 0.07)
					{
						_lastPing = now;
						float num2 = ((_wave != null) ? Math.Clamp((float)(value.At - _wave.Start) / Math.Max(0.1f, _wave.Duration), 0f, 1f) : 0f);
						ScanAudio.Play(Tuning.SoundPing, 0.5f, 1.4f - 0.6f * num2);
					}
				}
				if (!value.DepthKnown)
				{
					value.DepthKnown = true;
					MeasureDepth(value, localRoot, up);
				}
			}
		}
		foreach (OreDetectionId item in Remove)
		{
			Reveals.Remove(item);
		}
	}

	private static void MeasureDepth(Reveal r, Entity localRoot, Vector3 up)
	{
		BoundingBoxD bounds = r.Ore.Deposit.Bounds;
		Vector3D center = bounds.Center;
		Vector3D vector3D = (bounds.Max - bounds.Min) * 0.5;
		double num = (double)Math.Abs(up.X) * vector3D.X + (double)Math.Abs(up.Y) * vector3D.Y + (double)Math.Abs(up.Z) * vector3D.Z;
		Vector3D vector3D2 = center + (Vector3D)up * num;
		Vector3D? surface = CastRay(localRoot, vector3D2 + (Vector3D)(up * 300f), -up * 600f);
		if (surface.HasValue)
		{
			r.Surface = surface;
			r.Depth = (float)Vector3D.Dot(surface.Value - vector3D2, (Vector3D)up);
		}
	}

	private static void DrawGroundWave(ScanRenderer.View v, Entity localRoot, Wave w, double now)
	{
		float num = (float)(now - w.Start);
		float num2 = Math.Min(num * w.Speed, w.Range);
		float num3 = Math.Max(0f, num - w.Duration);
		float num4 = 1f - Math.Clamp(num3 / 0.8f, 0f, 1f);
		if (num4 <= 0f)
		{
			return;
		}
		int num5 = w.Front.Length;
		int length = w.Samples.GetLength(1);
		float num6 = Math.Clamp(num2 * 0.6f + 10f, 15f, 400f);
		for (int i = 0; i < num5; i++)
		{
			float x = (float)Math.PI * 2f * (float)i / (float)num5;
			Vector3 vector = w.Right * MathF.Cos(x) + w.Forward * MathF.Sin(x);
			if (!(num3 <= 0f))
			{
				continue;
			}
			Vector3D vector3D = w.Origin + (Vector3D)(vector * num2);
			Vector3D? vector3D2 = CastRay(localRoot, vector3D + (Vector3D)(w.Up * num6), -w.Up * (2f * num6));
			if (vector3D2.HasValue)
			{
				w.Front[i] = vector3D2.Value + (Vector3D)(w.Up * Tuning.LightHover);
			}
			Vector3D? vector3D3 = w.Front[i];
			if (vector3D3.HasValue)
			{
				Vector3D valueOrDefault = vector3D3.GetValueOrDefault();
				if ((i + _frame) % 3 == 0)
				{
					w.FrontVisible[i] = GroundVisible(localRoot, v.CamPos, valueOrDefault, w.Up);
				}
			}
			int num7 = Math.Min(length - 1, (int)(num2 / w.Step));
			w.Samples[i, num7] = w.Front[i];
			w.SampleVisible[i, num7] = w.FrontVisible[i];
		}
		float num8 = Math.Clamp(num2 / w.Range, 0f, 1f);
		float num9 = (1f - 0.35f * num8 * num8) * num4;
		int num10 = Math.Clamp((int)Tuning.WaveEchoes, 0, 6);
		float num11 = Math.Max(1f, Tuning.WaveEchoSpacing);
		for (int num12 = num10; num12 >= 1; num12--)
		{
			float num13 = num2 - (float)num12 * num11;
			if (!(num13 < 1f))
			{
				int num14 = Math.Min(length - 1, (int)(num13 / w.Step));
				RingB.Clear();
				VisB.Clear();
				for (int j = 0; j < num5; j++)
				{
					RingB.Add(w.Samples[j, num14]);
					VisB.Add(w.SampleVisible[j, num14]);
				}
				ScanRenderer.DrawWaveRing(v, RingB, VisB, num9 * (0.55f - 0.4f * (float)num12 / ((float)num10 + 1f)), front: false, now);
			}
		}
		RingA.Clear();
		VisA.Clear();
		for (int k = 0; k < num5; k++)
		{
			RingA.Add(w.Front[k]);
			VisA.Add(w.FrontVisible[k]);
		}
		ScanRenderer.DrawWaveRing(v, RingA, VisA, num9, front: true, now);
	}

	private static void DrawAirWave(ScanRenderer.View v, Wave w, double now)
	{
		float num = (float)(now - w.Start);
		float num2 = Math.Min(num * w.Speed, w.Range);
		float num3 = Math.Clamp(num2 / w.Range, 0f, 1f);
		float num4 = 1f - Math.Clamp((num - w.Duration) / 0.8f, 0f, 1f);
		if (!(num4 <= 0f))
		{
			ScanRenderer.DrawShell(v, w.Origin, w.Up, num2, (1f - 0.45f * num3 * num3) * num4, now);
		}
	}

	private static Reveal UpdateAim(ScanRenderer.View v, bool canMark, double now)
	{
		if (_clearMarker)
		{
			_clearMarker = false;
			if (_tracked != null)
			{
				Toast("MARKER CLEARED");
				Log.Write("Marker cleared (" + _tracked.Ore.Name + ")");
				_noRemark = _tracked.Ore.Id;
				_tracked = null;
			}
		}
		_hasMarker = _tracked != null;
		if (_tracked != null && !OreSurvey.Instance.Contains(_tracked.Ore.Id) && Vector3D.Distance(in v.CamPos, _tracked.Ore.Deposit.Bounds.Center) < 600.0)
		{
			Toast(_tracked.Ore.Name.ToUpperInvariant() + " DEPOSIT MINED OUT");
			_tracked = null;
		}
		Reveal best = null;
		float bestScore = float.MaxValue;
		Vector2 c = v.Screen / 2f;
		float u = v.U;
		foreach (Reveal value in Reveals.Values)
		{
			Consider(value);
		}
		Consider(_tracked);
		if (best != _aimCandidate)
		{
			_aimCandidate = best;
			_aimSince = now;
		}
		if (_noRemark.HasValue && (best == null || !best.Ore.Id.Equals(_noRemark.Value)))
		{
			_noRemark = null;
		}
		bool flag = best != null && _noRemark.HasValue;
		if (((best != null && best != _tracked) & canMark) && !flag && now - _aimSince >= (double)Tuning.MarkDwellSeconds)
		{
			_tracked = best;
			ScanAudio.Play(Tuning.SoundMarked, 0.8f);
			Toast("MARKED  " + best.Ore.Name.ToUpperInvariant());
			Log.Write($"Marked deposit {best.Ore.Id} ({best.Ore.Name}) at {best.Ore.Deposit.Bounds.Center}");
		}
		if (!canMark || flag)
		{
			return null;
		}
		return best;
		void Consider(Reveal r)
		{
			if (r != null && !(now < r.At) && (r == _tracked || !(now - r.At > (double)Tuning.RevealSeconds - 1.5)) && ScanRenderer.ScreenBox(v, r.Ore.Deposit.Bounds, out var min, out var max))
			{
				VoxelOutline.Result outline = r.Outline;
				Vector3D world = ((outline != null && outline.Cells > 0) ? r.Outline.Centroid : r.Ore.Deposit.Bounds.Center);
				float num = (v.Project(in world, out var p) ? Vector2.Distance(p, c) : float.MaxValue);
				float num2 = 24f * u;
				if (((c.X >= min.X - num2 && c.X <= max.X + num2 && c.Y >= min.Y - num2 && c.Y <= max.Y + num2) || !(num > 60f * u)) && num < bestScore)
				{
					bestScore = num;
					best = r;
				}
			}
		}
	}

	private static void DrawReveal(ScanRenderer.View v, Reveal r, double now, bool aimed)
	{
		float num = (float)(now - r.At);
		if (!(num < 0f))
		{
			float num2 = Math.Max(1f, Tuning.RevealSeconds);
			float num3 = ((num < num2 - 1.5f) ? 1f : Math.Clamp((num2 - num) / 1.5f, 0f, 1f));
			num3 *= Math.Clamp(num / 0.1f, 0f, 1f);
			if (!(num3 <= 0.01f))
			{
				ScanRenderer.DrawDeposit(v, r.Ore, r.Outline, num3, num, r.Surface, Detail(v, r), aimed, marked: false, now);
			}
		}
	}

	private static void DrawTracked(ScanRenderer.View v, Reveal r, double now, bool aimed)
	{
		float val = (float)(now - r.At);
		ScanRenderer.DrawDeposit(v, r.Ore, r.Outline, 1f, Math.Max(val, 1f), r.Surface, Detail(v, r), aimed, marked: true, now);
	}

	private static string Detail(ScanRenderer.View v, Reveal r)
	{
		ref readonly Vector3D camPos = ref v.CamPos;
		VoxelOutline.Result outline = r.Outline;
		double m = Vector3D.Distance(in camPos, (outline != null && outline.Cells > 0) ? r.Outline.Centroid : r.Ore.Deposit.Bounds.Center);
		string text;
		if (r.Surface.HasValue)
		{
			text = ((r.Depth <= 0.5f) ? "exposed" : $"{r.Depth:0} m deep");
		}
		else
		{
			text = "";
		}
		if (text.Length <= 0)
		{
			return ScanRenderer.FormatDistance(m);
		}
		return ScanRenderer.FormatDistance(m) + "  ·  " + text;
	}

	private static bool HasDrill(PlayerControllerComponent local, Entity localRoot, bool ship, double now)
	{
		bool flag;
		if (ship)
		{
			if (localRoot != _shipChecked || now - _shipCheckedAt > 1.0)
			{
				_shipChecked = localRoot;
				_shipCheckedAt = now;
				_shipHasDrill = false;
				Span<Entity> span = localRoot.TryGetDirectChilds();
				for (int i = 0; i < span.Length; i++)
				{
					if (IsDrill(span[i]))
					{
						_shipHasDrill = true;
						break;
					}
				}
			}
			flag = _shipHasDrill;
		}
		else
		{
			ToolsComponent toolsComponent = (local.GetTopControllable<CharacterControllableComponent>()?.Entity)?.TryGet<ToolsComponent>();
			Entity entity = toolsComponent?.LocalTool;
			flag = entity != null && !toolsComponent.IsEquipInProgress && IsDrill(entity);
		}
		if (flag != _drillLast)
		{
			_drillLast = flag;
			Log.Write(flag ? ("Drill ready (" + (ship ? "ship" : "hand") + ")") : "No drill: pulse scan unavailable");
		}
		return flag;
	}

	private static bool IsDrill(Entity e)
	{
		if (e.TryGet<DrillToolComponent>() == null && e.TryGet<DrillToolControllableComponent>() == null && e.TryGet<DrillBlockToolComponent>() == null)
		{
			return e.TryGet<DrillBlockToolControllableComponent>() != null;
		}
		return true;
	}

	private static bool IsGrounded(Entity localRoot, Vector3D origin, Vector3 up)
	{
		return CastRay(localRoot, origin + (Vector3D)(up * 0.5f), -up * (0.5f + Math.Max(0.5f, Tuning.GroundedHeight))).HasValue;
	}

	private static void Basis(Vector3 up, out Vector3 right, out Vector3 fwd)
	{
		Vector3 vector = ((Math.Abs(up.Y) < 0.9f) ? Vector3.UnitY : Vector3.UnitX);
		right = Vector3.Normalize(Vector3.Cross(up, vector));
		fwd = Vector3.Cross(right, up);
	}

	private static bool LineOfSight(Entity localRoot, Vector3D from, Vector3D to)
	{
		Vector3 vector = (Vector3)ILSpyHelper_AsRefReadOnly(to - from);
		float num = vector.Length();
		if (num < 0.5f)
		{
			return true;
		}
		return !CastRay(localRoot, from, vector * ((num - 0.4f) / num)).HasValue;
		static ref readonly T ILSpyHelper_AsRefReadOnly<T>(in T temp)
		{
			//ILSpy generated this function to help ensure overload resolution can pick the overload using 'in'
			return ref temp;
		}
	}

	private static bool GroundVisible(Entity localRoot, Vector3D from, Vector3D ground, Vector3 up)
	{
		Vector3D value = ground + (Vector3D)(up * 1.2f);
		Vector3 dir = (Vector3)ILSpyHelper_AsRefReadOnly(value - from);
		float num = dir.Length();
		if (num < 1f)
		{
			return true;
		}
		Vector3D? vector3D = CastRay(localRoot, from, dir);
		if (!vector3D.HasValue)
		{
			return true;
		}
		double num2 = Math.Max(2.0, (double)num * 0.03);
		return Vector3D.Distance(vector3D.Value, in value) <= num2;
		static ref readonly T ILSpyHelper_AsRefReadOnly<T>(in T temp)
		{
			//ILSpy generated this function to help ensure overload resolution can pick the overload using 'in'
			return ref temp;
		}
	}

	private static Vector3D? CastRay(Entity localRoot, Vector3D from, Vector3 dir)
	{
		try
		{
			IPhysics session = localRoot.GetSession<IPhysics>();
			Scene scene = localRoot.Scene;
			RayCastArgs args = new RayCastArgs
			{
				Position = from,
				Direction = dir
			};
			using Buffer<SweepQueryHit, Inline16<SweepQueryHit>> buffer = Keen.VRage.Library.Memory.Buffer.Inline16<SweepQueryHit>("SE2PulseScan");
			BufferReference<SweepQueryHit> hits = buffer;
			session.CastRay(hits, in args, CollisionPreset.Bodies);
			double num = double.MaxValue;
			for (int i = 0; i < buffer.Count; i++)
			{
				SweepQueryHit sweepQueryHit = buffer[i];
				if (!(sweepQueryHit.Fraction >= num))
				{
					Entity entity = Entity.TryGetFromDataEntity(new DEntityContext(scene, sweepQueryHit.Body));
					if (entity == null || entity.GetRoot() != localRoot)
					{
						num = sweepQueryHit.Fraction;
					}
				}
			}
			return (num <= 1.0) ? new Vector3D?(from + (Vector3D)(dir * (float)num)) : ((Vector3D?)null);
		}
		catch (Exception ex)
		{
			Once("rayerr", "Raycast error: " + ex);
			return null;
		}
	}

	private static float Lerp(float a, float b, float t)
	{
		return a + (b - a) * t;
	}
}
