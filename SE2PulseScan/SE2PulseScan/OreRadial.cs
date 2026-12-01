using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Media;
using Keen.Game2.Client.GameSystems;
using Keen.Game2.Client.UI.InGame;
using Keen.Game2.Client.UI.Library.Controls.QuickMenu;
using Keen.Game2.Client.UI.Library.Controls.RadialMenu;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Render;
using Keen.VRage.Library.Collections;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2PulseScan;

internal static class OreRadial
{
	private sealed class OrePanel : BaseRadialMenuPanel
	{
		public string Ore;
	}

	private static IObservableDisposable _screen;

	private static BaseRadialMenuPanel _hovered;

	private static bool _chosen;

	private static double _backdropUntil;

	private static ControlHintsSessionComponent _hints;

	private const string ClearId = "\u0001clear";

	public static bool IsOpen => _screen != null;

	public static event Action<string> Chosen;

	public static event Action ClearMarker;

	internal static void DeclareBackdrop(Feature f)
	{
		f.Postfix(typeof(QuickMenuScreen), "InitializeComponent", typeof(OreRadial), "ScreenInitPostfix");
	}

	private static void ScreenInitPostfix(Border ___PART_HitTestArea)
	{
		if ((double)Environment.TickCount64 / 1000.0 > _backdropUntil)
		{
			return;
		}
		_backdropUntil = 0.0;
		try
		{
			if (___PART_HitTestArea != null)
			{
				___PART_HitTestArea.Background = new SolidColorBrush(Color.FromArgb(165, 4, 7, 10));
			}
		}
		catch (Exception ex)
		{
			Log.Write("Radial backdrop failed: " + ex.Message);
		}
	}

	public static void Open(Session client, string current, bool hasMarker)
	{
		if (_screen != null)
		{
			return;
		}
		try
		{
			SessionInGameUISessionComponent sessionInGameUISessionComponent = client.SessionComponents.TryGet<SessionInGameUISessionComponent>();
			QuickMenuDefinition quickMenuDefinition = Singleton<DefinitionManager>.Instance.GetDefinitionsOfType<QuickMenuDefinition>().FirstOrDefault();
			if (sessionInGameUISessionComponent == null || quickMenuDefinition == null)
			{
				Log.Write($"Radial unavailable (ui {sessionInGameUISessionComponent != null}, quick menu definition {quickMenuDefinition != null})");
				return;
			}
			MergeableList<BaseRadialMenuPanel> mergeableList = new MergeableList<BaseRadialMenuPanel>();
			OrePanel orePanel = null;
			OrePanel orePanel2 = new OrePanel
			{
				Ore = null,
				DisplayName = "All ores",
				Icon = OreSurvey.Instance.AllIcon,
				HoverIcon = OreSurvey.Instance.AllIcon
			};
			mergeableList.Add(orePanel2);
			foreach (OreSurvey.OreKind kind in OreSurvey.Instance.Kinds)
			{
				OrePanel orePanel3 = new OrePanel
				{
					Ore = kind.Name,
					DisplayName = kind.Name,
					Icon = kind.ItemIcon,
					HoverIcon = kind.ItemIcon
				};
				mergeableList.Add(orePanel3);
				if (string.Equals(kind.Name, current, StringComparison.OrdinalIgnoreCase))
				{
					orePanel = orePanel3;
				}
			}
			if (hasMarker)
			{
				ResourceHandle<PngAsset>? icon = null;
				ResourceHandle<PngAsset>? hoverIcon = null;
				try
				{
					RadialMenuAvaloniaConfiguration configuration = Singleton<DefinitionManager>.Instance.GetConfiguration<RadialMenuAvaloniaConfiguration>();
					icon = configuration.QuickMenuReturnIcon;
					hoverIcon = configuration.QuickMenuReturnHoverIcon;
				}
				catch
				{
				}
				mergeableList.Add(new OrePanel
				{
					Ore = "\u0001clear",
					DisplayName = "Clear marker",
					Icon = icon,
					HoverIcon = hoverIcon
				});
			}
			if (orePanel == null)
			{
				orePanel = orePanel2;
			}
			OrePanel middlePanel = new OrePanel
			{
				Ore = orePanel.Ore,
				DisplayName = orePanel.DisplayName,
				Icon = orePanel.Icon,
				HoverIcon = orePanel.HoverIcon
			};
			_hovered = null;
			_chosen = false;
			_backdropUntil = (double)Environment.TickCount64 / 1000.0 + 2.0;
			QuickMenuData data = new QuickMenuData
			{
				RootMenu = new RadialMenuData(mergeableList, middlePanel)
			};
			QuickMenuScreenViewModel quickMenu = new QuickMenuScreenViewModel(quickMenuDefinition, data, OnSelected, (BaseRadialMenuPanel? panel) =>
			{
				_hovered = panel;
			});
			_screen = sessionInGameUISessionComponent.OpenQuickMenu(quickMenu);
			if (_screen == null)
			{
				Log.Write("Radial: OpenQuickMenu returned nothing");
				return;
			}
			_screen.OnDisposed += (IObservableDisposable _) =>
			{
				Closed();
			};
			_hints = client.SessionComponents.TryGet<ControlHintsSessionComponent>();
			try
			{
				_hints?.ViewModel?.HideHints();
			}
			catch
			{
			}
			Log.Write($"Radial opened ({mergeableList.Count} panels)");
		}
		catch (Exception ex)
		{
			Log.Write("Radial open failed: " + ex);
			_screen = null;
		}
	}

	public static void Release()
	{
		if (_screen != null)
		{
			Log.Write($"Radial released (chosen already: {_chosen}, hovered: {(_hovered as OrePanel)?.Ore ?? ((_hovered == null) ? "nothing" : "all ores")})");
			if (!_chosen && _hovered is OrePanel panel)
			{
				Choose(panel);
			}
			IObservableDisposable screen = _screen;
			try
			{
				screen.Dispose();
			}
			catch (Exception ex)
			{
				Log.Write("Radial close failed: " + ex.Message);
			}
			Closed();
		}
	}

	private static void Closed()
	{
		if (_screen != null || _hints != null)
		{
			_screen = null;
			try
			{
				_hints?.ViewModel?.RestoreHintVisibility();
			}
			catch
			{
			}
			_hints = null;
		}
	}

	private static void OnSelected(BaseRadialMenuPanel panel)
	{
		if (panel is OrePanel panel2)
		{
			Choose(panel2);
		}
	}

	private static void Choose(OrePanel panel)
	{
		if (!_chosen)
		{
			_chosen = true;
			if (panel.Ore == "\u0001clear")
			{
				Log.Write("Radial: clear marker");
				ClearMarker?.Invoke();
			}
			else
			{
				Log.Write("Radial: chose " + (panel.Ore ?? "all ores"));
				Chosen?.Invoke(panel.Ore);
			}
		}
	}
}
