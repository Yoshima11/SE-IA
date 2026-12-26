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

            // 1. GPS del jugador
            try
            {
                long playerId = Sandbox.ModAPI.MyAPIGateway.Session?.Player?.IdentityId ?? 0;
                var gpsList = new List<IMyGps>();
                Sandbox.ModAPI.MyAPIGateway.Session?.GPS?.GetGpsList(playerId, gpsList);
                if (gpsList != null)
                {
                    foreach (var g in gpsList)
                    {
                        if (g == null || string.IsNullOrEmpty(g.Name)) continue;
                        double d = VRageMath.Vector3D.Distance(shipPos, g.Coords);
                        if (d > 50000) continue; // 50 km
                        result.Add(new NavWaypoint
                        {
                            Name = g.Name,
                            GridName = "",
                            GridId = 0,
                            Coords = g.Coords,
                            Type = "GPS"
                        });
                    }
                }
            }
            catch { }

            // 2. Balizas y antenas de otras grillas + nombre de grilla (para DOCK / NAVIGATE genérico)
            foreach (var ent in MyEntities.GetEntities())
            {
                if (!(ent is MyCubeGrid other)) continue;
                if (other == grid) continue;

                double dGrid = VRageMath.Vector3D.Distance(shipPos, other.WorldMatrix.Translation);
                if (dGrid > 30000) continue;

                // Waypoint de la grilla en sí (útil para DOCK o "ve a la base")
                result.Add(new NavWaypoint
                {
                    Name = other.DisplayName,
                    GridName = other.DisplayName,
                    GridId = other.EntityId,
                    Coords = other.WorldMatrix.Translation,
                    Type = "Grid"
                });

                foreach (var b in other.GetFatBlocks<MyCubeBlock>())
                {
                    if (!(b is IMyTerminalBlock tb)) continue;
                    if (b is IMyBeacon beacon && beacon.Enabled && beacon.IsWorking)
                    {
                        result.Add(new NavWaypoint
                        {
                            Name = beacon.CustomName,
                            GridName = other.DisplayName,
                            GridId = other.EntityId,
                            Coords = beacon.GetPosition(),
                            Type = "Beacon"
                        });
                    }
                    else if (b is IMyRadioAntenna ant && ant.Enabled && ant.IsWorking)
                    {
                        result.Add(new NavWaypoint
                        {
                            Name = ant.CustomName,
                            GridName = other.DisplayName,
                            GridId = other.EntityId,
                            Coords = ant.GetPosition(),
                            Type = "Antenna"
                        });
                    }
                }
            }

            return result;
        }
    }
}
