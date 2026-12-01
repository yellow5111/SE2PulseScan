using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using Keen.VRage.Core;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Voxels.Components;
using Keen.VRage.Voxels.Storage;
using SE2Core;

namespace SE2PulseScan;

internal static class VoxelOutline
{
	public sealed class Result
	{
		public volatile Vector3D[] Segments;

		public Vector3[] Normals;

		public bool[] Convex;

		public Vector3D Centroid;

		public volatile bool Done;

		public int Lod;

		public int Cells;
	}

	private static readonly ConcurrentDictionary<VoxelStorageComponentBase, byte> Storages = new ConcurrentDictionary<VoxelStorageComponentBase, byte>();

	private static VoxelStorageComponentBase _lastSeen;

	private static readonly HashSet<string> Logged = new HashSet<string>();

	internal static void Declare(Feature f)
	{
		f.Postfix(typeof(VoxelStorageComponentBase), "ComputeCenteredTransform", typeof(VoxelOutline), "SeenPostfix");
	}

	private static void SeenPostfix(VoxelStorageComponentBase __instance)
	{
		if (__instance != _lastSeen)
		{
			_lastSeen = __instance;
			if (Storages.TryAdd(__instance, 0))
			{
				Once("storage", $"First voxel storage seen ({__instance.GetType().Name}, voxel size {__instance.VoxelSize} m)");
			}
		}
	}

	private static void Once(string key, string message)
	{
		lock (Logged)
		{
			if (!Logged.Add(key))
			{
				return;
			}
		}
		Log.Write(message);
	}

	public static Result Request(BoundingBoxD bounds, byte material)
	{
		Result result = new Result();
		if (!FindStorage(bounds.Center, out VoxelStorageComponentBase storage, out WorldTransform wt))
		{
			Once("nostorage", $"No voxel storage found for a deposit at {bounds.Center} ({Storages.Count} known)");
			result.Done = true;
			return result;
		}
		float voxelSize = storage.VoxelSize;
		Vector3I size = storage.Storage.Size;
		Vector3D vector3D = new Vector3D(voxelSize * 2f);
		Vector3D vector3D2 = bounds.Min - vector3D;
		Vector3D vector3D3 = bounds.Max + vector3D;
		Vector3D value = new Vector3D(double.MaxValue);
		Vector3D value2 = new Vector3D(double.MinValue);
		for (int i = 0; i < 8; i++)
		{
			Vector3D value3 = WorldTransform.TransformInv(new Vector3D(((i & 1) == 0) ? vector3D2.X : vector3D3.X, ((i & 2) == 0) ? vector3D2.Y : vector3D3.Y, ((i & 4) == 0) ? vector3D2.Z : vector3D3.Z), wt) / voxelSize;
			value = Vector3D.Min(in value, in value3);
			value2 = Vector3D.Max(in value2, in value3);
		}
		Vector3I min = Vector3I.Clamp(Vector3D.FloorToInt(in value), Vector3I.Zero, size - 1);
		Vector3I max = Vector3I.Clamp(Vector3D.CeilToInt(in value2), Vector3I.Zero, size - 1);
		int maxCells = Math.Max(1000, (int)Tuning.OutlineMaxCells);
		int maxEdges = Math.Max(100, (int)Tuning.OutlineMaxEdges);
		byte threshold = (byte)Math.Clamp((int)Tuning.OutlineContentThreshold, 1, 255);
		Task.Run(() =>
		{
			try
			{
				Build(storage, wt, min, max, material, threshold, maxCells, maxEdges, result);
			}
			catch (Exception ex)
			{
				Once("builderr", "Outline build failed: " + ex);
			}
			finally
			{
				result.Done = true;
			}
		});
		return result;
	}

	private static bool FindStorage(Vector3D point, out VoxelStorageComponentBase found, out WorldTransform wt)
	{
		found = null;
		wt = default;
		foreach (VoxelStorageComponentBase key in Storages.Keys)
		{
			byte value;
			try
			{
				if (key.Entity == null || key.Storage == null)
				{
					Storages.TryRemove(key, out value);
					continue;
				}
				WorldTransform worldTransform = key.ComputeCenteredTransform();
				Vector3D vector3D = WorldTransform.TransformInv(point, worldTransform) / key.VoxelSize;
				Vector3I size = key.Storage.Size;
				if (vector3D.X < 0.0 || vector3D.Y < 0.0 || vector3D.Z < 0.0 || vector3D.X >= (double)size.X || vector3D.Y >= (double)size.Y || vector3D.Z >= (double)size.Z)
				{
					continue;
				}
				found = key;
				wt = worldTransform;
				return true;
			}
			catch
			{
				Storages.TryRemove(key, out value);
			}
		}
		return false;
	}

	private static void Build(VoxelStorageComponentBase storage, WorldTransform wt, Vector3I min, Vector3I max, byte material, byte threshold, int maxCells, int maxEdges, Result result)
	{
		for (int i = 0; i <= 4; i++)
		{
			Vector3I vector3I = Shift(min, i);
			Vector3I vector3I2 = Shift(max, i);
			Vector3I vector3I3 = vector3I2 - vector3I + 1;
			long num = (long)vector3I3.X * (long)vector3I3.Y * vector3I3.Z;
			if (num > maxCells && i < 4)
			{
				continue;
			}
			bool[] array = new bool[num];
			int num2 = 0;
			Vector3D zero = Vector3D.Zero;
			StorageData target = new StorageData(vector3I3, StorageDataTypeFlags.ContentAndMaterial, sanitizeData: true, "SE2PulseScan");
			try
			{
				storage.ReadRange(ref target, StorageDataTypeFlags.ContentAndMaterial, i, vector3I, vector3I2);
				for (int j = 0; j < vector3I3.Z; j++)
				{
					for (int k = 0; k < vector3I3.Y; k++)
					{
						for (int l = 0; l < vector3I3.X; l++)
						{
							if (target.Material(l, k, j) == material && target.Content(l, k, j) >= threshold)
							{
								array[l + vector3I3.X * (k + vector3I3.Y * j)] = true;
								num2++;
								zero += new Vector3D(l, k, j);
							}
						}
					}
				}
			}
			finally
			{
				target.Dispose();
			}
			List<Vector3D> list = new List<Vector3D>();
			List<Vector3> list2 = new List<Vector3>();
			List<bool> list3 = new List<bool>();
			if (num2 > 0 && !Edges(array, vector3I3, vector3I, i, storage.VoxelSize, wt, list, list2, list3, maxEdges) && i < 4)
			{
				Once("lodup", $"Outline over the edge budget at LOD {i}, trying coarser");
				continue;
			}
			double num3 = storage.VoxelSize * (float)(1 << i);
			if (num2 > 0)
			{
				Vector3D vector3D = zero / num2;
				result.Centroid = WorldTransform.Transform(new Vector3D(((double)vector3I.X + vector3D.X) * num3, ((double)vector3I.Y + vector3D.Y) * num3, ((double)vector3I.Z + vector3D.Z) * num3), in wt);
			}
			result.Lod = i;
			result.Cells = num2;
			result.Normals = list2.ToArray();
			result.Convex = list3.ToArray();
			result.Segments = list.ToArray();
			Once("built", $"First outline built: {num2} ore cells at LOD {i}, {list.Count / 2} edges");
			break;
		}
	}

	private static Vector3I Shift(Vector3I v, int lod)
	{
		return new Vector3I(v.X >> lod, v.Y >> lod, v.Z >> lod);
	}

	private static bool Edges(bool[] occ, Vector3I n, Vector3I minL, int lod, float voxelSize, WorldTransform wt, List<Vector3D> points, List<Vector3> normals, List<bool> convex, int maxEdges)
	{
		int[] array = new int[3] { n.X, n.Y, n.Z };
		double scale = voxelSize * (float)(1 << lod);
		Vector3[] array2 = new Vector3[3]
		{
			Vector3.Transform(Vector3.UnitX, wt.Orientation),
			Vector3.Transform(Vector3.UnitY, wt.Orientation),
			Vector3.Transform(Vector3.UnitZ, wt.Orientation)
		};
		int num = 0;
		int a;
		for (a = 0; a < 3; a++)
		{
			int b = (a + 1) % 3;
			int c = (a + 2) % 3;
			int[] p = new int[3];
			int pc;
			for (pc = 0; pc <= array[c]; pc++)
			{
				int pb;
				for (pb = 0; pb <= array[b]; pb++)
				{
					int num2 = -1;
					int num3 = 0;
					int pa;
					for (pa = 0; pa <= array[a]; pa++)
					{
						int num4 = 0;
						if (pa < array[a])
						{
							bool flag = Cell(-1, -1);
							bool flag2 = Cell(-1, 0);
							bool flag3 = Cell(0, -1);
							bool flag4 = Cell(0, 0);
							int num5 = (flag ? 1 : 0) + (flag2 ? 1 : 0) + (flag3 ? 1 : 0) + (flag4 ? 1 : 0);
							if (num5 == 1 || num5 == 3 || (num5 == 2 && flag == flag4))
							{
								num4 = (int)((flag ? 1u : 0u) | (uint)(flag2 ? 2 : 0) | (uint)(flag3 ? 4 : 0)) | (flag4 ? 8 : 0);
							}
						}
						if (num2 >= 0 && num4 != num3)
						{
							if (++num > maxEdges)
							{
								return false;
							}
							p[a] = num2;
							p[b] = pb;
							p[c] = pc;
							points.Add(World(p[0], p[1], p[2]));
							p[a] = pa;
							points.Add(World(p[0], p[1], p[2]));
							AddNormals(num3, array2[b], array2[c], normals, convex);
							num2 = -1;
						}
						if (num4 != 0 && num2 < 0)
						{
							num2 = pa;
							num3 = num4;
						}
					}
					bool Cell(int db, int dc)
					{
						p[a] = pa;
						p[b] = pb + db;
						p[c] = pc + dc;
						return Occ(p[0], p[1], p[2]);
					}
				}
			}
		}
		return true;
		bool Occ(int x, int y, int z)
		{
			if (x >= 0 && y >= 0 && z >= 0 && x < n.X && y < n.Y && z < n.Z)
			{
				return occ[x + n.X * (y + n.Y * z)];
			}
			return false;
		}
		Vector3D World(int x, int y, int z)
		{
			return WorldTransform.Transform(new Vector3D(((double)(minL.X + x) - 0.5) * scale, ((double)(minL.Y + y) - 0.5) * scale, ((double)(minL.Z + z) - 0.5) * scale), in wt);
		}
	}

	private static void AddNormals(int mask, Vector3 B, Vector3 C, List<Vector3> normals, List<bool> convex)
	{
		bool flag = (((mask & 1) != 0) ? 1 : 0) + (((mask & 2) != 0) ? 1 : 0) + (((mask & 4) != 0) ? 1 : 0) + (((mask & 8) != 0) ? 1 : 0) == 3;
		int num = (flag ? (~mask & 0xF) : mask);
		int num2 = (((num & 1) != 0) ? 1 : (((num & 2) != 0) ? 2 : (((num & 4) != 0) ? 4 : 8)));
		bool flag2 = num2 == 1 || num2 == 2;
		bool num3 = num2 == 1 || num2 == 4;
		Vector3 vector = (flag2 ? B : (-B));
		Vector3 vector2 = (num3 ? C : (-C));
		if (flag)
		{
			vector = -vector;
			vector2 = -vector2;
		}
		normals.Add(vector);
		normals.Add(vector2);
		convex.Add(!flag);
	}
}
