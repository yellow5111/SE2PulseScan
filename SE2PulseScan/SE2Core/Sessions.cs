using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Utils;

namespace SE2Core;

internal static class Sessions
{
	public static Session? Client { get; private set; }

	public static Session? Server { get; private set; }

	public static void Refresh()
	{
		Session session = null;
		Session session2 = null;
		if (Singleton<VRageCore>.Instance.Engine?.Scene?.UserObject is GameCoreScene gameCoreScene)
		{
			Entity gameClient = gameCoreScene.GameClientEntity();
			session2 = gameClient?.TryGet<WorldSessionComponent>()?.OwnedSession;
			session = gameCoreScene.GameServerEntity()?.TryGet<WorldSessionComponent>()?.OwnedSession;
			if (session == null)
			{
				foreach (Entity entity in gameCoreScene.Entities)
				{
					if (entity != gameClient)
					{
						Session session3 = entity.TryGet<WorldSessionComponent>()?.OwnedSession;
						if (session3 != null && session3 != session2)
						{
							session = session3;
							break;
						}
					}
				}
			}
		}
		if (session2 != Client)
		{
			Log.Write((session2 != null) ? "Client session attached." : "Client session gone.");
		}
		if (session != Server)
		{
			Log.Write((session != null) ? "Server session attached." : "No server session (menu, or joined someone else's game).");
		}
		Client = session2;
		Server = session;
	}
}
