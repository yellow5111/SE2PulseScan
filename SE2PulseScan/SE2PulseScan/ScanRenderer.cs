using System;
using System.Collections.Generic;
using Keen.Game2.Client.GameSystems.CameraSystems;
using Keen.Game2.Client.GameSystems.GPS;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Contracts;
using SE2Core;

namespace SE2PulseScan;

internal static class ScanRenderer
{
	public sealed class View : IDisposable
	{
		private const int PrimitivesPerBatch = 250;

		private const int PrimitivesPerFrame = 8000;

		public readonly CameraComponent Camera;

		public readonly Font Font;

		public readonly float TextScale;

		public readonly float U;

		public readonly Vector2 Screen;

		public readonly Vector3D CamPos;

		private readonly UISystem _ui;

		private ImmediateDrawBatch _batch;

		private int _inBatch;

		private int _total;

		public View(CameraComponent camera, UISystem ui, Font font, float textScale, float u, Vector2 screen, Vector3D camPos)
		{
			Camera = camera;
			_ui = ui;
			Font = font;
			TextScale = textScale;
			U = u;
			Screen = screen;
			CamPos = camPos;
		}

		private ImmediateDrawBatch Batch(int cost)
		{
			if (_total + cost > 8000)
			{
				if (Logged.Add("framecap"))
				{
					Log.Write($"HUD primitive budget ({8000}/frame) reached - the rest of this frame is skipped");
				}
				return null;
			}
			if (_batch == null || _inBatch + cost > 250)
			{
				_batch?.Dispose();
				_batch = _ui.CreateImmediateMainViewBatch(50);
				_inBatch = 0;
			}
			_inBatch += cost;
			_total += cost;
			return _batch;
		}

		public void DrawLine(Vector2 from, Vector2 to, ColorSRGB color, float width)
		{
			Batch(1)?.DrawLine(from, to, color, width);
		}

		public void DrawPath(ReadOnlySpan<QuadraticBezier2> splines, ColorSRGB color, float width)
		{
			if (splines.Length > 0)
			{
				Batch(splines.Length)?.DrawPath(splines, color, width);
			}
		}

		public void DrawFill(ReadOnlySpan<QuadraticBezier2> edges, ColorSRGB color)
		{
			Batch(4 + edges.Length)?.DrawFill(edges, color);
		}

		public void DrawString(Font font, Vector2 at, ColorSRGB color, string text, float scale, bool ignoreBounds)
		{
			Batch(1)?.DrawString(font, at, color, text, scale, ignoreBounds);
		}

		public void DrawImage(ResourceHandle texture, in BoundingBox2 destination, ColorSRGB color, bool ignoreBounds)
		{
			Batch(1)?.DrawImage(texture, in destination, color, ignoreBounds, null, (BoundingBox2I?)null);
		}

		public void Dispose()
		{
			_batch?.Dispose();
			_batch = null;
		}

		public bool Project(in Vector3D world, out Vector2 p)
		{
			Vector3 projectedPosition = Camera.WorldToProjected(in world);
			if (projectedPosition.Z <= 0f)
			{
				p = default;
				return false;
			}
			p = Camera.NormalizedScreenToScreenPoint(Camera.ProjectedToScreenPointNormalized(projectedPosition));
			return true;
		}

		public Vector2 DirectionTo(in Vector3D world)
		{
			Vector3 projectedPosition = Camera.WorldToProjected(in world);
			Vector2 vector = Camera.NormalizedScreenToScreenPoint(Camera.ProjectedToScreenPointNormalized(projectedPosition)) - Screen / 2f;
			if (projectedPosition.Z <= 0f)
			{
				vector = -vector;
			}
			if (!(vector.LengthSquared() < 0.0001f))
			{
				return Vector2.Normalize(vector);
			}
			return new Vector2(0f, 1f);
		}

		public bool OnScreen(Vector2 p, float margin = 0f)
		{
			if (p.X > 0f - margin && p.Y > 0f - margin && p.X < Screen.X + margin)
			{
				return p.Y < Screen.Y + margin;
			}
			return false;
		}

		public float PixelsFor(float meters, double distance)
		{
			float num = Math.Clamp(Camera.FieldOfView, 0.1f, 3f);
			return (float)((double)meters / Math.Max(0.5, distance) * (double)(Screen.Y / 2f) / (double)MathF.Tan(num / 2f));
		}
	}

	private struct CurvePoint
	{
		public Vector2 P;

		public float Width;
	}

	private static readonly ColorSRGB Accent = new ColorSRGB(90, 180, 215);

	private static readonly ColorSRGB TextMain = new ColorSRGB(235, 238, 240);

	private static readonly ColorSRGB TextDim = new ColorSRGB(170, 180, 186);

	private static readonly ColorSRGB Panel = new ColorSRGB(10, 14, 18, 200);

	private static readonly ColorSRGB LightCore = new ColorSRGB(255, 248, 235);

	private static readonly ColorSRGB LightGlow = new ColorSRGB(255, 200, 130);

	private static readonly ColorSRGB White = new ColorSRGB(255, 255, 255);

	private static readonly ColorSRGB Shadow = new ColorSRGB(0, 0, 0, 170);

	private const int MaxFills = 40;

	private static int _fills;

	private static readonly HashSet<string> Logged = new HashSet<string>();

	private static readonly List<CurvePoint> Run = new List<CurvePoint>();

	private static readonly List<List<CurvePoint>> Runs = new List<List<CurvePoint>>();

	private static readonly Stack<List<CurvePoint>> RunPool = new Stack<List<CurvePoint>>();

	private static readonly QuadraticBezier2[] Splines = new QuadraticBezier2[64];

	private static readonly List<Vector3D?> ShellRing = new List<Vector3D?>();

	private static readonly int[,] BoxEdges = new int[12, 2]
	{
		{ 0, 1 },
		{ 1, 3 },
		{ 3, 2 },
		{ 2, 0 },
		{ 4, 5 },
		{ 5, 7 },
		{ 7, 6 },
		{ 6, 4 },
		{ 0, 4 },
		{ 1, 5 },
		{ 2, 6 },
		{ 3, 7 }
	};

	public static void BeginFrame()
	{
		_fills = 0;
	}

	private static void CollectRuns(View v, List<Vector3D?> points, List<bool> visible, float bandMeters)
	{
		foreach (List<CurvePoint> run in Runs)
		{
			run.Clear();
			RunPool.Push(run);
		}
		Runs.Clear();
		int count = points.Count;
		if (count < 2)
		{
			return;
		}
		float num = v.Screen.X * 0.3f;
		int num2 = 0;
		for (int i = 0; i < count; i++)
		{
			if (!Usable(i))
			{
				num2 = i + 1;
				break;
			}
		}
		List<CurvePoint> list = null;
		Vector2 value = default;
		for (int j = 0; j <= count; j++)
		{
			int num3 = (num2 + j) % count;
			bool flag = Usable(num3) && v.Project(points[num3].Value, out var p) && v.OnScreen(p, v.Screen.X * 0.5f);
			Vector2 p2 = default;
			if (flag)
			{
				v.Project(points[num3].Value, out p2);
			}
			if (flag && list != null && Vector2.Distance(value, p2) > num)
			{
				flag = false;
			}
			if (!flag)
			{
				list = null;
				continue;
			}
			if (list == null)
			{
				list = ((RunPool.Count > 0) ? RunPool.Pop() : new List<CurvePoint>());
				Runs.Add(list);
			}
			double distance = Vector3D.Distance(in v.CamPos, points[num3].Value);
			list.Add(new CurvePoint
			{
				P = p2,
				Width = v.PixelsFor(bandMeters, distance)
			});
			value = p2;
		}
		bool Usable(int index)
		{
			if (points[index].HasValue)
			{
				if (visible != null)
				{
					return visible[index];
				}
				return true;
			}
			return false;
		}
	}

	private static void StrokeRun(View v, List<CurvePoint> run, ColorSRGB color, float alpha, float widthScale, float minWidth, float maxWidth)
	{
		int count = run.Count;
		if (count < 2 || alpha <= 0.01f)
		{
			return;
		}
		int num = 0;
		float num2 = 0f;
		for (int i = 0; i < count - 1; i++)
		{
			Vector2 vector = ((i == 0) ? run[0].P : Mid(i - 1));
			Vector2 to = ((i == count - 2) ? run[count - 1].P : Mid(i));
			Splines[num++] = ((i == 0 || i == count - 2) ? new QuadraticBezier2(vector, to) : new QuadraticBezier2(vector, to, run[i].P));
			num2 += run[i].Width;
			if (num == 12 || i == count - 2)
			{
				float width = Math.Clamp(num2 / (float)num * widthScale, minWidth, maxWidth);
				v.DrawPath(Splines.AsSpan(0, num), Fade(color, alpha), width);
				num = 0;
				num2 = 0f;
			}
		}
		Vector2 Mid(int num3)
		{
			return (run[num3].P + run[num3 + 1].P) * 0.5f;
		}
	}

	public static void DrawWaveRing(View v, List<Vector3D?> points, List<bool> visible, float alpha, bool front, double time)
	{
		float u = v.U;
		CollectRuns(v, points, visible, Math.Max(0.1f, Tuning.WaveBandWidth));
		float widthScale = Math.Max(1f, Tuning.WaveGlowWidth / Math.Max(0.1f, Tuning.WaveBandWidth));
		foreach (List<CurvePoint> run in Runs)
		{
			if (front)
			{
				StrokeRun(v, run, LightGlow, alpha * 0.12f, widthScale, 4f * u, 60f * u);
				StrokeRun(v, run, LightGlow, alpha * 0.35f, 1f, 2f * u, 22f * u);
				StrokeRun(v, run, LightCore, alpha * 0.95f, 0.3f, 1.3f * u, 6f * u);
			}
			else
			{
				StrokeRun(v, run, LightGlow, alpha * 0.45f, 0.6f, 1.2f * u, 12f * u);
			}
		}
	}

	public static void DrawShell(View v, Vector3D origin, Vector3 up, float r, float alpha, double time)
	{
		if (alpha <= 0.01f || r < 1f)
		{
			return;
		}
		float u = v.U;
		Vector3 vector = ((Math.Abs(up.Y) < 0.9f) ? Vector3.UnitY : Vector3.UnitX);
		Vector3 vector2 = Vector3.Normalize(Vector3.Cross(up, vector));
		Vector3 vector3 = Vector3.Cross(vector2, up);
		(float, float, float, bool)[] array = new (float, float, float, bool)[4]
		{
			(0f, r * 0.94f, alpha * 0.35f, false),
			(0.45f, r, alpha * 0.55f, false),
			(-0.45f, r, alpha * 0.55f, false),
			(0f, r, alpha, true)
		};
		for (int i = 0; i < array.Length; i++)
		{
			(float, float, float, bool) tuple = array[i];
			ShellRing.Clear();
			Vector3D vector3D = origin + (Vector3D)(up * (tuple.Item2 * MathF.Sin(tuple.Item1)));
			float num = tuple.Item2 * MathF.Cos(tuple.Item1);
			for (int j = 0; j < 96; j++)
			{
				float x = (float)Math.PI * 2f * (float)j / 96f;
				ShellRing.Add(vector3D + (Vector3D)((vector2 * MathF.Cos(x) + vector3 * MathF.Sin(x)) * num));
			}
			CollectRuns(v, ShellRing, null, 2f);
			foreach (List<CurvePoint> run in Runs)
			{
				if (tuple.Item4)
				{
					StrokeRun(v, run, LightGlow, tuple.Item3 * 0.14f, 4f, 6f * u, 50f * u);
					StrokeRun(v, run, LightGlow, tuple.Item3 * 0.4f, 1.2f, 2.5f * u, 16f * u);
					StrokeRun(v, run, LightCore, tuple.Item3 * 0.95f, 0.35f, 1.4f * u, 5f * u);
				}
				else
				{
					StrokeRun(v, run, LightGlow, tuple.Item3 * 0.5f, 0.6f, 1.2f * u, 8f * u);
				}
			}
		}
	}

	public static void DrawReleaseFlash(View v, float t, float charge, bool ground)
	{
		float u = v.U;
		Vector2 c = v.Screen / 2f;
		float num = v.Screen.Length() / 2f;
		float t2 = EaseOutCubic(Math.Clamp(t, 0f, 1f));
		float num2 = (1f - t) * (0.25f + 0.3f * charge);
		float squash = (ground ? 0.45f : 1f);
		Ellipse(v, c, Lerp(30f * u, num, t2), squash, Fade(LightGlow, num2), (2f + 4f * charge) * u, 64);
		Ellipse(v, c, Lerp(15f * u, num * 0.7f, t2), squash, Fade(White, num2 * 0.4f), 1.2f * u, 64);
	}

	public static bool ScreenBox(View v, BoundingBoxD box, out Vector2 min, out Vector2 max)
	{
		min = new Vector2(float.MaxValue);
		max = new Vector2(float.MinValue);
		bool result = false;
		for (int i = 0; i < 8; i++)
		{
			Vector3D world = new Vector3D(((i & 1) == 0) ? box.Min.X : box.Max.X, ((i & 2) == 0) ? box.Min.Y : box.Max.Y, ((i & 4) == 0) ? box.Min.Z : box.Max.Z);
			if (v.Project(in world, out var p))
			{
				min = Vector2.Min(min, p);
				max = Vector2.Max(max, p);
				result = true;
			}
		}
		return result;
	}

	public static void DrawDeposit(View v, OreSurvey.Ore ore, VoxelOutline.Result outline, float alpha, float age, Vector3D? surface, string detail, bool aimed, bool marked, double time)
	{
		float u = v.U;
		OreSurvey.OreKind kind = ore.Kind;
		ColorSRGB color = kind.Color;
		float num = 1f - Math.Clamp(age / 0.6f, 0f, 1f);
		float num2;
		if (aimed)
		{
			num2 = 0.75f + 0.25f * MathF.Sin((float)time * 8f);
		}
		else
		{
			num2 = (marked ? 0.9f : 0.75f);
		}
		ColorSRGB color2 = Mix(color, White, 0.25f + 0.75f * num);
		BoundingBoxD bounds = ore.Deposit.Bounds;
		Vector3D value = ((outline != null && outline.Cells > 0) ? outline.Centroid : bounds.Center);
		Vector3D[] array = ((outline != null) ? outline.Segments : null);
		bool flag = (aimed | marked) || num > 0f || Vector3D.Distance(in v.CamPos, in value) < (double)Tuning.OutlineGlowDistance;
		if (array != null && array.Length >= 2 && outline.Normals != null)
		{
			Vector3[] normals = outline.Normals;
			bool[] convex = outline.Convex;
			for (int i = 0; i + 1 < array.Length; i += 2)
			{
				if (!convex[i / 2])
				{
					continue;
				}
				Vector3 vector = (Vector3)ILSpyHelper_AsRefReadOnly((array[i] + array[i + 1]) * 0.5 - v.CamPos);
				bool flag2 = Vector3.Dot(normals[i], vector) < 0f;
				bool flag3 = Vector3.Dot(normals[i + 1], vector) < 0f;
				if (flag2 != flag3 && v.Project(in array[i], out var p) && v.Project(in array[i + 1], out var p2))
				{
					if (flag)
					{
						v.DrawLine(p, p2, Fade(color, alpha * (0.16f + 0.5f * num) * num2), (8f + 10f * num) * u);
					}
					v.DrawLine(p, p2, Fade(color2, alpha * num2 + 0.1f), (2f + 1.5f * num) * u);
				}
			}
		}
		else if (outline != null && !outline.Done)
		{
			if (v.Project(in value, out var p3))
			{
				Diamond(v, p3, (5f + 2f * MathF.Sin((float)time * 10f)) * u, Fade(color, alpha), 1.8f * u);
			}
		}
		else
		{
			Span<Vector2> span = stackalloc Vector2[8];
			Span<bool> span2 = stackalloc bool[8];
			for (int j = 0; j < 8; j++)
			{
				Vector3D world = new Vector3D(((j & 1) == 0) ? bounds.Min.X : bounds.Max.X, ((j & 2) == 0) ? bounds.Min.Y : bounds.Max.Y, ((j & 4) == 0) ? bounds.Min.Z : bounds.Max.Z);
				span2[j] = v.Project(in world, out span[j]);
			}
			for (int k = 0; k < 12; k++)
			{
				int index = BoxEdges[k, 0];
				int index2 = BoxEdges[k, 1];
				if (span2[index] && span2[index2])
				{
					v.DrawLine(span[index], span[index2], Fade(color2, alpha * 0.8f), 1.6f * u);
				}
			}
		}
		if ((aimed | marked) && ScreenBox(v, bounds, out var min, out var max) && v.OnScreen((min + max) / 2f))
		{
			float value2 = 10f * u;
			min -= new Vector2(value2);
			max += new Vector2(value2);
			float num3 = Math.Clamp(Math.Min(max.X - min.X, max.Y - min.Y) * 0.25f, 6f * u, 22f * u);
			ColorSRGB color3 = Fade(aimed ? White : color, aimed ? 0.9f : 0.7f);
			Corner(v, min, num3, num3, color3, 1.8f * u);
			Corner(v, new Vector2(max.X, min.Y), 0f - num3, num3, color3, 1.8f * u);
			Corner(v, new Vector2(min.X, max.Y), num3, 0f - num3, color3, 1.8f * u);
			Corner(v, max, 0f - num3, 0f - num3, color3, 1.8f * u);
		}
		if (surface.HasValue && v.Project(surface.Value, out var p4) && v.Project(in value, out var p5))
		{
			DashedLine(v, p4, p5, Fade(color, alpha * 0.55f), 1.3f * u, 6f * u, time);
			Diamond(v, p4, 6f * u, Fade(color, alpha), 1.8f * u);
		}
		if (v.Project(surface ?? value, out var p6) && v.OnScreen(p6))
		{
			OreLabel(v, p6 + new Vector2(12f * u, -30f * u), kind, detail, alpha, marked);
		}
		else if (marked)
		{
			EdgePointer(v, value, kind, detail);
		}
		static ref readonly T ILSpyHelper_AsRefReadOnly<T>(in T temp)
		{
			//ILSpy generated this function to help ensure overload resolution can pick the overload using 'in'
			return ref temp;
		}
	}

	private static void EdgePointer(View v, Vector3D target, OreSurvey.OreKind kind, string detail)
	{
		float u = v.U;
		Vector2 vector = v.Screen / 2f;
		Vector2 vector2 = v.DirectionTo(in target);
		float num = 70f * u;
		float val;
		if (vector2.X > 0.001f)
		{
			val = (v.Screen.X - num - vector.X) / vector2.X;
		}
		else
		{
			val = ((vector2.X < -0.001f) ? ((num - vector.X) / vector2.X) : float.MaxValue);
		}
		float val2;
		if (vector2.Y > 0.001f)
		{
			val2 = (v.Screen.Y - num - vector.Y) / vector2.Y;
		}
		else
		{
			val2 = ((vector2.Y < -0.001f) ? ((num - vector.Y) / vector2.Y) : float.MaxValue);
		}
		Vector2 vector3 = vector + vector2 * Math.Min(val, val2);
		Vector2 vector4 = new Vector2(0f - vector2.Y, vector2.X);
		Vector2 vector5 = vector3 + vector2 * 18f * u;
		v.DrawLine(vector5, vector3 + vector4 * 9f * u, Fade(kind.Color, 0.95f), 2.5f * u);
		v.DrawLine(vector5, vector3 - vector4 * 9f * u, Fade(kind.Color, 0.95f), 2.5f * u);
		OreLabel(v, vector3 - vector2 * 30f * u + new Vector2(-40f * u, -14f * u), kind, detail, 0.95f, marked: true);
	}

	private static void OreLabel(View v, Vector2 at, OreSurvey.OreKind kind, string detail, float alpha, bool marked)
	{
		float u = v.U;
		float textScale = v.TextScale;
		string text = (marked ? (kind.Name.ToUpperInvariant() + "  ·  MARKED") : kind.Name.ToUpperInvariant());
		Vector2 vector = v.Font.MeasureString(text) * textScale;
		Vector2 vector2 = v.Font.MeasureString(detail) * textScale * 0.85f;
		float num = (kind.HudIcon.HasValue ? (vector.Y + vector2.Y) : 0f);
		float num2 = Math.Max(vector.X, vector2.X);
		float num3 = vector.Y + vector2.Y + 2f * u;
		float num4 = ((num > 0f) ? (num + 6f * u) : 0f) + num2;
		float num5 = 10f * u;
		at = new Vector2(Math.Clamp(at.X, num5 + 6f * u, Math.Max(num5 + 6f * u, v.Screen.X - num5 - 8f * u - num4)), Math.Clamp(at.Y, num5 + 4f * u, Math.Max(num5 + 4f * u, v.Screen.Y - num5 - 4f * u - num3)));
		float num6 = at.X + ((num > 0f) ? (num + 6f * u) : 0f);
		FillRect(v, at.X - 6f * u, at.Y - 4f * u, num6 + num2 + 8f * u, at.Y + num3 + 4f * u, Fade(Panel, alpha * 0.85f));
		v.DrawLine(new Vector2(at.X - 6f * u, at.Y - 4f * u), new Vector2(at.X - 6f * u, at.Y + num3 + 4f * u), Fade(kind.Color, alpha), 2.5f * u);
		if (num > 0f)
		{
			v.DrawImage(kind.HudIcon.Value, new BoundingBox2(at, at + new Vector2(num, num)), Fade(White, alpha), ignoreBounds: false);
		}
		Text(v, v.Font, new Vector2(num6, at.Y), text, textScale, Fade(TextMain, alpha));
		Text(v, v.Font, new Vector2(num6, at.Y + vector.Y + 2f * u), detail, textScale * 0.85f, Fade(TextDim, alpha));
	}

	public static void DrawMarkProgress(View v, float progress, OreSurvey.OreKind kind)
	{
		if (!(progress <= 0.05f))
		{
			float u = v.U;
			Vector2 c = v.Screen / 2f;
			float r = 20f * u;
			Arc(v, c, r, 0f, (float)Math.PI * 2f, Fade(Panel, 0.5f), 4f * u, 40);
			Arc(v, c, r, 0f, Math.Clamp(progress, 0f, 1f) * ((float)Math.PI * 2f), Fade(kind.Color, 0.95f), 2.5f * u, 40);
		}
	}

	public static void DrawChargeHud(View v, float charge, float range, OreSurvey.OreKind kind, double time)
	{
		float u = v.U;
		Vector2 c = v.Screen / 2f;
		float num = 34f * u;
		bool flag = charge >= 1f;
		float num2 = (flag ? (0.65f + 0.35f * MathF.Sin((float)time * 10f)) : 1f);
		Arc(v, c, num, 0f, (float)Math.PI * 2f, Fade(Panel, 0.6f), 5f * u, 64);
		Arc(v, c, num, 0f, charge * ((float)Math.PI * 2f), Fade(LightGlow, 0.95f * num2), 3f * u, 64);
		if (flag)
		{
			Arc(v, c, num + 7f * u, 0f, (float)Math.PI * 2f, Fade(White, 0.35f * num2), 1.2f * u, 64);
		}
		string text = ((kind == null) ? "ALL ORES" : kind.Name.ToUpperInvariant()) + "   " + FormatDistance(range);
		float textScale = v.TextScale;
		Vector2 vector = v.Font.MeasureString(text) * textScale;
		float num3 = ((kind != null && kind.HudIcon.HasValue) ? (vector.Y * 1.2f) : 0f);
		float num4 = vector.X + ((num3 > 0f) ? (num3 + 6f * u) : 0f);
		Vector2 vector2 = new Vector2(c.X - num4 / 2f, c.Y + num + 16f * u);
		FillRect(v, vector2.X - 8f * u, vector2.Y - 4f * u, vector2.X + num4 + 8f * u, vector2.Y + Math.Max(vector.Y, num3) + 4f * u, Fade(Panel, 0.8f));
		if (num3 > 0f)
		{
			v.DrawImage(kind.HudIcon.Value, new BoundingBox2(vector2, vector2 + new Vector2(num3, num3)), White, ignoreBounds: false);
		}
		Text(v, v.Font, vector2 + new Vector2((num3 > 0f) ? (num3 + 6f * u) : 0f, (Math.Max(vector.Y, num3) - vector.Y) / 2f), text, textScale, TextMain);
	}

	public static void DrawIdleHint(View v, float cooldown, OreSurvey.OreKind kind, bool ship, string pulse, string radial)
	{
		float u = v.U;
		float num = v.TextScale * 0.85f;
		string value = ((kind == null) ? "all ores" : kind.Name);
		string text = ((cooldown > 0f) ? "scanner recharging" : $"[{pulse}] ore scan{(ship ? " (ship)" : "")}      [{radial}] target: {value}");
		Vector2 vector = v.Font.MeasureString(text) * num;
		Vector2 at = new Vector2(v.Screen.X / 2f - vector.X / 2f, v.Screen.Y * 0.8f);
		FillRect(v, at.X - 8f * u, at.Y - 3f * u, at.X + vector.X + 8f * u, at.Y + vector.Y + 3f * u, Fade(Panel, 0.6f));
		Text(v, v.Font, at, text, num, Fade(TextDim, 0.95f));
		if (cooldown > 0f)
		{
			v.DrawLine(new Vector2(at.X, at.Y + vector.Y + 3f * u), new Vector2(at.X + vector.X * cooldown, at.Y + vector.Y + 3f * u), Fade(Accent, 0.8f), 2f * u);
		}
	}

	public static void DrawToast(View v, float textScale, string text, float age)
	{
		float num = Math.Clamp(Math.Min(age / 0.1f, (2.2f - age) / 0.4f), 0f, 1f);
		if (!(num <= 0.01f))
		{
			float u = v.U;
			Vector2 vector = v.Font.MeasureString(text) * textScale;
			Vector2 at = new Vector2(v.Screen.X / 2f - vector.X / 2f, v.Screen.Y * 0.22f);
			FillRect(v, at.X - 12f * u, at.Y - 5f * u, at.X + vector.X + 12f * u, at.Y + vector.Y + 5f * u, Fade(Panel, num * 0.85f));
			v.DrawLine(new Vector2(at.X - 12f * u, at.Y + vector.Y + 5f * u), new Vector2(at.X + vector.X + 12f * u, at.Y + vector.Y + 5f * u), Fade(Accent, num), 2f * u);
			Text(v, v.Font, at, text, textScale, Fade(TextMain, num));
		}
	}

	public static string FormatDistance(double m)
	{
		if (m >= 1000.0)
		{
			return $"{m / 1000.0:0.00} km";
		}
		return $"{m:0} m";
	}

	private static void Text(View v, Font font, Vector2 at, string text, float scale, ColorSRGB color)
	{
		float num = Math.Max(1f, scale);
		v.DrawString(font, at + new Vector2(num, num), GPSMarkerHelpers.ApplyOpacity(Shadow, (float)(int)color.A / 255f), text, scale, ignoreBounds: false);
		v.DrawString(font, at, color, text, scale, ignoreBounds: false);
	}

	private static void Corner(View v, Vector2 p, float dx, float dy, ColorSRGB color, float width)
	{
		v.DrawLine(p, p + new Vector2(dx, 0f), color, width);
		v.DrawLine(p, p + new Vector2(0f, dy), color, width);
	}

	private static void DashedLine(View v, Vector2 a, Vector2 b, ColorSRGB color, float width, float dash, double time)
	{
		float num = Vector2.Distance(a, b);
		if (num < 1f || num > 3000f)
		{
			return;
		}
		Vector2 vector = (b - a) / num;
		for (float num2 = 0f - (float)(time * 20.0 % (double)(dash * 2f)); num2 < num; num2 += dash * 2f)
		{
			float num3 = Math.Max(0f, num2);
			float num4 = Math.Min(num, num2 + dash);
			if (num4 > num3)
			{
				v.DrawLine(a + vector * num3, a + vector * num4, color, width);
			}
		}
	}

	private static void Diamond(View v, Vector2 p, float d, ColorSRGB color, float width)
	{
		Vector2 vector = p + new Vector2(0f, 0f - d);
		Vector2 vector2 = p + new Vector2(d, 0f);
		Vector2 vector3 = p + new Vector2(0f, d);
		Vector2 vector4 = p + new Vector2(0f - d, 0f);
		v.DrawLine(vector, vector2, color, width);
		v.DrawLine(vector2, vector3, color, width);
		v.DrawLine(vector3, vector4, color, width);
		v.DrawLine(vector4, vector, color, width);
	}

	private static Vector2 OnCircle(Vector2 c, float r, float angle)
	{
		return c + new Vector2(MathF.Sin(angle) * r, (0f - MathF.Cos(angle)) * r);
	}

	private static void Arc(View v, Vector2 c, float r, float start, float sweep, ColorSRGB color, float width, int segments)
	{
		int num = Math.Max(1, (int)Math.Ceiling((float)segments * Math.Abs(sweep) / ((float)Math.PI * 2f)));
		Vector2 vector = OnCircle(c, r, start);
		for (int i = 1; i <= num; i++)
		{
			Vector2 vector2 = OnCircle(c, r, start + sweep * (float)i / (float)num);
			v.DrawLine(vector, vector2, color, width);
			vector = vector2;
		}
	}

	private static void Ellipse(View v, Vector2 c, float r, float squash, ColorSRGB color, float width, int segments)
	{
		Vector2 vector = c + new Vector2(0f, (0f - r) * squash);
		for (int i = 1; i <= segments; i++)
		{
			float x = (float)Math.PI * 2f * (float)i / (float)segments;
			Vector2 vector2 = c + new Vector2(MathF.Sin(x) * r, (0f - MathF.Cos(x)) * r * squash);
			v.DrawLine(vector, vector2, color, width);
			vector = vector2;
		}
	}

	private static void FillRect(View v, float x0, float y0, float x1, float y1, ColorSRGB color)
	{
		if (_fills < 40 && !(x1 - x0 > 2000f) && !(y1 - y0 > 600f))
		{
			_fills++;
			Span<QuadraticBezier2> span = stackalloc QuadraticBezier2[4];
			Vector2 vector = new Vector2(x0, y0);
			Vector2 vector2 = new Vector2(x1, y0);
			Vector2 vector3 = new Vector2(x1, y1);
			Vector2 vector4 = new Vector2(x0, y1);
			span[0] = new QuadraticBezier2(vector, vector2);
			span[1] = new QuadraticBezier2(vector2, vector3);
			span[2] = new QuadraticBezier2(vector3, vector4);
			span[3] = new QuadraticBezier2(vector4, vector);
			v.DrawFill(span, color);
		}
	}

	private static ColorSRGB Mix(ColorSRGB a, ColorSRGB b, float t)
	{
		t = Math.Clamp(t, 0f, 1f);
		return new ColorSRGB((byte)((float)(int)a.R + (float)(b.R - a.R) * t), (byte)((float)(int)a.G + (float)(b.G - a.G) * t), (byte)((float)(int)a.B + (float)(b.B - a.B) * t), a.A);
	}

	private static float Lerp(float a, float b, float t)
	{
		return a + (b - a) * t;
	}

	private static float EaseOutCubic(float x)
	{
		return 1f - MathF.Pow(1f - x, 3f);
	}

	private static ColorSRGB Fade(ColorSRGB color, float opacity)
	{
		return GPSMarkerHelpers.ApplyOpacity(color, Math.Clamp(opacity, 0f, 1f));
	}
}
