using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Tools.Voxels;
using Keen.Game2.Simulation.WorldObjects.Voxels;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Render;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Voxels.Components;
using Keen.VRage.Voxels.Definitions;
using SE2Core;

namespace SE2PulseScan;

internal sealed class OreSurvey : IVoxelMaterialDepositConsumer, IEquatable<IVoxelMaterialDepositConsumer>
{
	public sealed class OreKind
	{
		public string Name;

		public ColorSRGB Color;

		public ResourceHandle<PngAsset>? ItemIcon;

		public ResourceHandle<TextureAsset>? HudIcon;
	}

	public struct Ore
	{
		public OreDetectionId Id;

		public VoxelMaterialDeposit Deposit;

		public OreKind Kind;

		public string Name => Kind.Name;

		public ColorSRGB Color => Kind.Color;
	}

	private static readonly ColorSRGB[] Palette = new ColorSRGB[14]
	{
		new ColorSRGB(240, 180, 80),
		new ColorSRGB(230, 125, 80),
		new ColorSRGB(175, 220, 95),
		new ColorSRGB(235, 110, 150),
		new ColorSRGB(255, 215, 100),
		new ColorSRGB(185, 155, 240),
		new ColorSRGB(95, 210, 175),
		new ColorSRGB(225, 225, 225),
		new ColorSRGB(240, 90, 80),
		new ColorSRGB(200, 195, 95),
		new ColorSRGB(250, 170, 130),
		new ColorSRGB(140, 230, 165),
		new ColorSRGB(205, 120, 230),
		new ColorSRGB(220, 200, 150)
	};

	public static readonly OreSurvey Instance = new OreSurvey();

	private readonly ObservableCollection<VoxelMaterialDefinition> _materials = new ObservableCollection<VoxelMaterialDefinition>();

	private readonly object _sync = new object();

	private readonly Dictionary<OreDetectionId, VoxelMaterialDeposit> _deposits = new Dictionary<OreDetectionId, VoxelMaterialDeposit>();

	private readonly Dictionary<VoxelMaterialDefinition, OreKind> _info = new Dictionary<VoxelMaterialDefinition, OreKind>();

	private Session _session;

	private DEntityContext _consumer;

	private float _extent;

	private bool _created;

	private bool _loggedFirst;

	public List<OreKind> Kinds { get; } = new List<OreKind>();

	public ResourceHandle<PngAsset>? AllIcon { get; private set; }

	public ReadOnlyObservableCollection<VoxelMaterialDefinition> Filter { get; }

	public int Count
	{
		get
		{
			lock (_sync)
			{
				return _deposits.Count;
			}
		}
	}

	private OreSurvey()
	{
		Filter = new ReadOnlyObservableCollection<VoxelMaterialDefinition>(_materials);
	}

	public void OnDetectionAdded(OreDetectionId id, VoxelMaterialDeposit deposit)
	{
		lock (_sync)
		{
			_deposits[id] = deposit;
		}
		if (!_loggedFirst)
		{
			_loggedFirst = true;
			Log.Write($"First ore deposit reported: {Kind(deposit.Material).Name} at {deposit.Bounds.Center}, size {deposit.Bounds.Max - deposit.Bounds.Min}");
		}
	}

	public void OnDetectionRemoved(OreDetectionId id, VoxelMaterialDeposit deposit)
	{
		lock (_sync)
		{
			_deposits.Remove(id);
		}
	}

	bool IEquatable<IVoxelMaterialDepositConsumer>.Equals(IVoxelMaterialDepositConsumer other)
	{
		return this == other;
	}

	public void Tick(Session session, Vector3D? position)
	{
		if (session != _session)
		{
			_session = session;
			_created = false;
			_consumer = default;
			lock (_sync)
			{
				_deposits.Clear();
			}
		}
		if (!position.HasValue)
		{
			return;
		}
		float num = Math.Max(Tuning.MaxRange, Tuning.MinRange) * Math.Max(1f, Tuning.ShipRangeMultiplier) + 50f;
		if (!_created)
		{
			if (LoadMaterials())
			{
				_consumer = session.Scene.AddEntity(new VoxelMaterialDepositConsumerData(this), new WorldTransform(position.Value), new BoundingBoxData
				{
					BoundingBox = BoundingBox.CreateFromHalfExtent(Vector3.Zero, num)
				});
				_extent = num;
				_created = true;
				Log.Write($"Ore survey consumer created (half extent {num:0} m, {_materials.Count} ore materials)");
			}
			return;
		}
		if (Math.Abs(num - _extent) > 1f)
		{
			_consumer.Set(new BoundingBoxData
			{
				BoundingBox = BoundingBox.CreateFromHalfExtent(Vector3.Zero, num)
			});
			_extent = num;
			Log.Write($"Ore survey range changed (half extent {num:0} m)");
		}
		WorldTransform worldTransform = _consumer.GetWorldTransform();
		if (Vector3D.DistanceSquared(in worldTransform.Position, position.Value) > 25.0)
		{
			_consumer.SetWorldTransform(new WorldTransform(position.Value));
		}
	}

	public void Collect(Vector3D origin, double range, List<(Ore Ore, double Distance)> into)
	{
		into.Clear();
		double num = range * range;
		lock (_sync)
		{
			foreach (KeyValuePair<OreDetectionId, VoxelMaterialDeposit> deposit in _deposits)
			{
				double num2 = deposit.Value.Bounds.DistanceSquared(in origin);
				if (!(num2 > num))
				{
					into.Add((new Ore
					{
						Id = deposit.Key,
						Deposit = deposit.Value,
						Kind = Kind(deposit.Value.Material)
					}, Math.Sqrt(num2)));
				}
			}
		}
		into.Sort(((Ore Ore, double Distance) a, (Ore Ore, double Distance) b) => a.Distance.CompareTo(b.Distance));
	}

	public bool Contains(OreDetectionId id)
	{
		lock (_sync)
		{
			return _deposits.ContainsKey(id);
		}
	}

	public OreKind KindByName(string name)
	{
		if (name != null)
		{
			return Kinds.Find((OreKind k) => string.Equals(k.Name, name, StringComparison.OrdinalIgnoreCase));
		}
		return null;
	}

	private bool LoadMaterials()
	{
		try
		{
			DefinitionManager instance = Singleton<DefinitionManager>.Instance;
			List<VoxelMaterialDefinition> list = instance.GetDefinitionsOfType<OreDetectorComponentDefinition>().SelectMany((OreDetectorComponentDefinition d) => d.DetectableOreMaterials).Distinct()
				.ToList();
			if (list.Count == 0)
			{
				Log.Write("No ore detector definitions with detectable ores found yet");
				return false;
			}
			Dictionary<VoxelMaterialDefinition, VoxelMaterialGameDefinition> dictionary = new Dictionary<VoxelMaterialDefinition, VoxelMaterialGameDefinition>();
			foreach (VoxelMaterialGameDefinition item in instance.GetDefinitionsOfType<VoxelMaterialGameDefinition>())
			{
				foreach (VoxelMaterialDefinition item2 in item.VoxelMaterialDefinition)
				{
					dictionary[item2] = item;
				}
			}
			OreDetectorHUDConfiguration oreDetectorHUDConfiguration = null;
			try
			{
				oreDetectorHUDConfiguration = instance.GetConfiguration<OreDetectorHUDConfiguration>();
			}
			catch
			{
			}
			_materials.Clear();
			_info.Clear();
			Kinds.Clear();
			foreach (VoxelMaterialDefinition item3 in list)
			{
				_materials.Add(item3);
				string text = null;
				ItemDefinition itemDefinition = null;
				try
				{
					if (dictionary.TryGetValue(item3, out var value) && value.YieldType != null)
					{
						itemDefinition = value.YieldType;
						text = itemDefinition.DisplayName.EvaluateText();
					}
				}
				catch
				{
				}
				if (string.IsNullOrWhiteSpace(text))
				{
					text = (string)item3.Name;
				}
				text = text.Replace(" Ore", "", StringComparison.OrdinalIgnoreCase).Trim();
				OreKind oreKind = KindByName(text);
				if (oreKind == null)
				{
					oreKind = new OreKind
					{
						Name = text
					};
					Kinds.Add(oreKind);
				}
				try
				{
					OreKind oreKind2 = oreKind;
					ResourceHandle<PngAsset>? itemIcon = oreKind2.ItemIcon;
					if (!itemIcon.HasValue)
					{
						oreKind2.ItemIcon = itemDefinition?.Icon;
					}
				}
				catch
				{
				}
				try
				{
					OreKind oreKind2 = oreKind;
					ResourceHandle<TextureAsset>? hudIcon = oreKind2.HudIcon;
					if (!hudIcon.HasValue)
					{
						oreKind2.HudIcon = oreDetectorHUDConfiguration?.GetVoxelMaterialMarker(item3)?.Icon;
					}
				}
				catch
				{
				}
				_info[item3] = oreKind;
			}
			Kinds.Sort((OreKind a, OreKind b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
			for (int num = 0; num < Kinds.Count; num++)
			{
				Kinds[num].Color = Palette[num % Palette.Length];
			}
			string[] array = new string[3] { "OreDetector", "Detector", "Drill" };
			foreach (string hint in array)
			{
				ItemDefinition itemDefinition2 = instance.GetDefinitionsOfType<ItemDefinition>().FirstOrDefault((ItemDefinition d) => (d.DebugName ?? "").Contains(hint, StringComparison.OrdinalIgnoreCase));
				if (itemDefinition2 != null)
				{
					AllIcon = itemDefinition2.Icon;
					Log.Write("'All ores' icon from item " + itemDefinition2.DebugName);
					break;
				}
			}
			Log.Write("Ores: " + string.Join(", ", Kinds.Select((OreKind k) => $"{k.Name}(item icon {(k.ItemIcon.HasValue ? "yes" : "no")}, hud icon {(k.HudIcon.HasValue ? "yes" : "no")})")));
			return true;
		}
		catch (Exception ex)
		{
			Log.Write("Loading ore materials failed: " + ex);
			return false;
		}
	}

	private OreKind Kind(VoxelMaterialDefinition m)
	{
		if (m == null || !_info.TryGetValue(m, out OreKind value))
		{
			return new OreKind
			{
				Name = ((m != null) ? ((string)m.Name) : "Ore"),
				Color = new ColorSRGB(230, 230, 230)
			};
		}
		return value;
	}
}
