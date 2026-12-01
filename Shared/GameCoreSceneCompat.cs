#if SE2_40
global using IGameHost = Keen.Game2.Simulation.Replication.IGameServer;
#endif
using Keen.Game2.Simulation.RuntimeSystems;
using Keen.VRage.DCS.Components;

namespace Keen.Game2.Simulation.RuntimeSystems.CoreScenes;

internal static class GameCoreSceneCompat
{
#if SE2_40
	public static Entity? GameClientEntity(this GameCoreScene scene) => scene.GameClient;

	public static Entity? GameServerEntity(this GameCoreScene scene) => scene.GameServer;
#else
	public static Entity? GameClientEntity(this GameCoreScene scene)
	{
		Entity? e = null;
		scene.ForEach<IGameClientOwner>(o => e ??= o.GameClient?.CoreEntity);
		return e;
	}

	public static Entity? GameServerEntity(this GameCoreScene scene)
	{
		Entity? e = null;
		scene.ForEach<IGameServerOwner>(o => e ??= o.GameServer?.CoreEntity);
		return e;
	}
#endif
}
