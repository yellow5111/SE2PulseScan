using System;
using System.Threading;
using HarmonyLib;
using Keen.VRage.Core;
using Keen.VRage.Core.Plugins;
using Keen.VRage.Library.Utils;
using SE2Core;
using SE2PulseScan.Game;

namespace SE2PulseScan;

public class PulseScanPlugin : IPlugin, IDisposable
{
	private readonly Timer _timer;

	private bool _installed;

	private int _tickQueued;

	private volatile bool _disposed;

	public PulseScanPlugin(PluginHost host)
	{
		Log.Init("PulseScan");
		Log.Write("Plugin loaded.");
		_timer = new Timer((object? _) =>
		{
			Pump();
		}, null, TimeSpan.FromSeconds(2L), TimeSpan.FromSeconds(1L));
	}

	private void Pump()
	{
		try
		{
			if (!_disposed && ManualSingleton<VRageCore>.HasValue)
			{
				if (!_installed)
				{
					_installed = true;
					try
					{
						Feature.InstallAll(new Harmony("se2.PulseScan".ToLowerInvariant()));
					}
					catch (Exception value)
					{
						Log.Write($"Install failed: {value}");
					}
				}
				if (Interlocked.CompareExchange(ref _tickQueued, 1, 0) == 0)
				{
					Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() =>
					{
						Interlocked.Exchange(ref _tickQueued, 0);
						if (!_disposed)
						{
							try
							{
								Sessions.Refresh();
							}
							catch (Exception ex2)
							{
								Log.Write("Session refresh failed: " + ex2.Message);
							}
							Hooks.Tick();
						}
					});
				}
			}
		}
		catch (Exception ex)
		{
			Log.Write("Pump error: " + ex.Message);
		}
		Log.Flush();
	}

	public void Dispose()
	{
		_disposed = true;
		_timer.Dispose();
		Log.Close();
	}
}
