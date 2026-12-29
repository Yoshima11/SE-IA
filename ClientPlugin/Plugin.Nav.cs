using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities;
using Sandbox.ModAPI.Ingame;
using VRage.Game.ModAPI;
using VRage.Game.ModAPI.Ingame;

namespace ClientPlugin
{
    public partial class Plugin
    {
        private sealed class NavWaypoint
        {
            public string Name;
            public string GridName;
            public long GridId;
            public VRageMath.Vector3D Coords;
            public string Type; // "GPS", "Beacon", "Antenna", "Grid"
            public string Relation; // "Ally", "Neutral", "Enemy", "Unknown"
        }

        // Devuelve todos los waypoints navegables visibles desde la grilla del jugador:
        // - GPS del jugador (MyAPIGateway.Session.GPS)
        // - Balizas y antenas de otras grillas (cercanas)
        // - Posiciones de otras grillas (para DOCK/NAVIGATE genérico)
        private static List<NavWaypoint> GetActiveNavigationWaypoints(MyCubeGrid grid)
        {
            var result = new List<NavWaypoint>();
            if (grid == null) return result;

            var shipPos = grid.WorldMatrix.Translation;
            long playerId = Sandbox.Game.World.MySession.Static?.LocalPlayerId ?? 0;

            string ComputeRelation(MyCubeGrid other)
            {
                try
                {
                    bool anyEnemy = other.GetFatBlocks<MyCubeBlock>().Any(b =>
                        b.OwnerId != 0 &&
                        b.GetUserRelationToOwner(playerId) == VRage.Game.MyRelationsBetweenPlayerAndBlock.Enemies);
                    bool anyAlly = other.GetFatBlocks<MyCubeBlock>().Any(b =>
                        b.OwnerId != 0 &&
                        (b.GetUserRelationToOwner(playerId) == VRage.Game.MyRelationsBetweenPlayerAndBlock.Friends ||
                         b.GetUserRelationToOwner(playerId) == VRage.Game.MyRelationsBetweenPlayerAndBlock.Owner));
                    if (anyEnemy) return "Enemy";
                    if (anyAlly) return "Ally";
                    return "Neutral";
                }
                catch { return "Unknown"; }
            }

            // 1. GPS del jugador
            try
            {
                long identityId = Sandbox.ModAPI.MyAPIGateway.Session?.Player?.IdentityId ?? 0;
                var gpsList = new List<IMyGps>();
                Sandbox.ModAPI.MyAPIGateway.Session?.GPS?.GetGpsList(identityId, gpsList);
                if (gpsList != null)
                {
                    foreach (var g in gpsList)
                    {
                        if (g == null || string.IsNullOrEmpty(g.Name)) continue;
                        double d = VRageMath.Vector3D.Distance(shipPos, g.Coords);
                        if (d > 50000) continue;
                        result.Add(new NavWaypoint
                        {
                            Name = g.Name,
                            GridName = "",
                            GridId = 0,
                            Coords = g.Coords,
                            Type = "GPS",
                            Relation = "Unknown"
                        });
                    }
                }
            }
            catch { }

            // 2. Balizas y antenas de otras grillas + nombre de grilla
            foreach (var ent in MyEntities.GetEntities())
            {
                if (!(ent is MyCubeGrid other)) continue;
                if (other == grid) continue;

                // Grids a 15 km (igual que AppendSignalsContext). Antes 30 km, lo que
                // permitía al LLM ver grids a 17+ km que no debería.
                double dGrid = VRageMath.Vector3D.Distance(shipPos, other.WorldMatrix.Translation);
                if (dGrid > 15000) continue;

                string relation = ComputeRelation(other);

                result.Add(new NavWaypoint
                {
                    Name = other.DisplayName,
                    GridName = other.DisplayName,
                    GridId = other.EntityId,
                    Coords = other.WorldMatrix.Translation,
                    Type = "Grid",
                    Relation = relation
                });

                foreach (var b in other.GetFatBlocks<MyCubeBlock>())
                {
                    if (!(b is IMyTerminalBlock tb)) continue;
                    if (b is IMyBeacon beacon && beacon.Enabled && beacon.IsWorking)
                    {
                        // Solo si la nave está dentro del radio de emisión
                        double d = VRageMath.Vector3D.Distance(shipPos, beacon.GetPosition());
                        if (d > beacon.Radius) continue;
                        result.Add(new NavWaypoint
                        {
                            Name = beacon.CustomName,
                            GridName = other.DisplayName,
                            GridId = other.EntityId,
                            Coords = beacon.GetPosition(),
                            Type = "Beacon",
                            Relation = relation
                        });
                    }
                    else if (b is IMyRadioAntenna ant && ant.Enabled && ant.IsWorking)
                    {
                        double d = VRageMath.Vector3D.Distance(shipPos, ant.GetPosition());
                        if (d > ant.Radius) continue;
                        result.Add(new NavWaypoint
                        {
                            Name = ant.CustomName,
                            GridName = other.DisplayName,
                            GridId = other.EntityId,
                            Coords = ant.GetPosition(),
                            Type = "Antenna",
                            Relation = relation
                        });
                    }
                }
            }

            return result;
        }
    }
}
