using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using Sandbox.ModAPI.Ingame;
using VRage.Game.ModAPI;
using VRageMath;

namespace ClientPlugin
{
    public partial class Plugin
    {
        private enum OrderKind { Action, Question, Mixed, Chat }

        private OrderKind Classify(string order)
        {
            var lower = (order ?? "").ToLowerInvariant();
            bool hasQuestion = lower.Contains("?") ||
                lower.Contains("qué") || lower.Contains("que ") || lower.Contains("cuál") ||
                lower.Contains("cómo") || lower.Contains("cuánto") || lower.Contains("cuánta") ||
                lower.Contains("dónde") || lower.Contains("estado") || lower.Contains("info") ||
                lower.Contains("dime") || lower.Contains("muestra") || lower.Contains("hay") ||
                lower.Contains("what") || lower.Contains("how") || lower.Contains("which");

            bool hasAction = lower.Contains("enciende") || lower.Contains("apaga") ||
                lower.Contains("pon") || lower.Contains("sube") || lower.Contains("baja") ||
                lower.Contains("mueve") || lower.Contains("gira") || lower.Contains("detén") ||
                lower.Contains("activa") || lower.Contains("desactiva") || lower.Contains("abre") ||
                lower.Contains("cierra") || lower.Contains("inicia") || lower.Contains("lanza") ||
                lower.Contains("cambia") || lower.Contains("renombra") || lower.Contains("quita") ||
                lower.Contains("turn on") || lower.Contains("turn off") || lower.Contains("set") ||
                lower.Contains("stop") || lower.Contains("start");

            if (hasQuestion && hasAction) return OrderKind.Mixed;
            if (hasQuestion) return OrderKind.Question;
            if (hasAction) return OrderKind.Action;
            return OrderKind.Chat;
        }

        private double GetDistanceToPlayer(VRage.Game.ModAPI.Ingame.IMyCubeGrid grid, Sandbox.ModAPI.Ingame.IMyProgrammableBlock pb = null)
        {
            var player = MySession.Static?.LocalHumanPlayer?.Character;
            if (player == null) return double.MaxValue;
            var pos = player.WorldMatrix.Translation;
            double dGrid = grid != null ? Vector3D.Distance(pos, grid.WorldMatrix.Translation) : double.MaxValue;
            double dPb = pb != null ? Vector3D.Distance(pos, pb.WorldMatrix.Translation) : double.MaxValue;
            return Math.Min(dGrid, dPb);
        }

        private (Sandbox.ModAPI.Ingame.IMyProgrammableBlock pb, MyCubeGrid grid) FindTarget(string targetGrid, bool silent = false)
        {
            var candidates = new List<(Sandbox.ModAPI.Ingame.IMyProgrammableBlock pb, MyCubeGrid grid)>();
            var seenPbIds = new HashSet<long>();

            try
            {
                foreach (var entity in MyEntities.GetEntities())
                {
                    if (entity is MyCubeGrid grid)
                    {
                        if (grid.IsPreview || grid.Physics == null || grid.Closed || grid.MarkedForClose) continue;
                        foreach (var block in GetConstructBlocks(grid))
                        {
                            if (block is Sandbox.ModAPI.Ingame.IMyProgrammableBlock pb &&
                                (pb.CustomName ?? "").IndexOf(PbName, StringComparison.OrdinalIgnoreCase) >= 0 &&
                                seenPbIds.Add(pb.EntityId))
                            {
                                var mainGrid = (pb.CubeGrid as MyCubeGrid) ?? grid;
                                if (mainGrid.IsPreview || mainGrid.Physics == null || mainGrid.Closed || mainGrid.MarkedForClose) continue;
                                candidates.Add((pb, mainGrid));
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { if (!silent) Dbg("ERROR FindTarget: " + ex); return (null, null); }

            if (candidates.Count == 0) { if (!silent) Dbg("FindTarget: ningún PB con " + PbName); return (null, null); }

            var ctrlEnt = MySession.Static?.LocalHumanPlayer?.Controller?.ControlledEntity?.Entity;
            var controlled = (ctrlEnt as MyCubeGrid) ?? (ctrlEnt as MyCubeBlock)?.CubeGrid;

            if (!string.IsNullOrEmpty(targetGrid))
            {
                var q = Normalize(targetGrid);
                var matching = candidates
                    .Where(c => Normalize(c.grid.DisplayName) == q || Normalize(c.grid.DisplayName).Contains(q))
                    .OrderBy(c => c.grid == controlled ? -1.0 : GetDistanceToPlayer(c.grid, c.pb))
                    .ToList();

                if (matching.Count > 0) return matching[0];

                var resolved = ResolveGrid(targetGrid);
                if (resolved != null)
                {
                    var byResolved = candidates
                        .Where(c => c.grid == resolved || Normalize(c.grid.DisplayName) == Normalize(resolved.DisplayName))
                        .OrderBy(c => GetDistanceToPlayer(c.grid, c.pb))
                        .FirstOrDefault();
                    if (byResolved.pb != null) return byResolved;
                }

                if (!silent) Dbg($"FindTarget: grid '{targetGrid}' no encontrada con PB");
                return (null, null);
            }

            if (controlled != null)
            {
                var ctrlGroup = MyCubeGridGroups.Static?.Mechanical?.GetGroup(controlled);
                foreach (var c in candidates)
                {
                    if (c.grid == controlled || (ctrlGroup != null && ctrlGroup.Nodes.Any(n => n.NodeData == c.grid)))
                    {
                        if (!silent) Dbg($"FindTarget: auto -> malla de cabina/asiento '{c.grid.DisplayName}'");
                        return c;
                    }
                }
            }

            var nearest = candidates
                .Select(c => (c.pb, c.grid, dist: GetDistanceToPlayer(c.grid, c.pb)))
                .OrderBy(x => x.dist)
                .First();

            if (!silent) Dbg($"FindTarget: auto -> rejilla más cercana '{nearest.grid.DisplayName}' ({nearest.dist:0} m)");
            return (nearest.pb, nearest.grid);
        }

        private static bool IsProtectedPb(MyCubeBlock block)
        {
            if (block is Sandbox.ModAPI.Ingame.IMyProgrammableBlock)
            {
                var tb = block as Sandbox.ModAPI.Ingame.IMyTerminalBlock;
                string name = tb?.CustomName ?? "";
                return name.IndexOf(PbName, StringComparison.OrdinalIgnoreCase) >= 0;
            }
            return false;
        }

        private static string Normalize(string s) =>
            (s ?? "").ToLowerInvariant().Replace(" ", "").Replace("_", "").Replace("-", "");

        private MyCubeGrid ResolveGrid(string query)
        {
            if (string.IsNullOrWhiteSpace(query)) return null;
            var q = Normalize(query);

            var exactMatches = new List<MyCubeGrid>();
            var partialMatches = new List<MyCubeGrid>();

            foreach (var entity in MyEntities.GetEntities())
            {
                if (entity is MyCubeGrid grid)
                {
                    var name = Normalize(grid.DisplayName);
                    if (name == q) exactMatches.Add(grid);
                    else if (name.Contains(q)) partialMatches.Add(grid);
                }
            }

            if (exactMatches.Count > 0)
                return exactMatches.OrderBy(g => GetDistanceToPlayer(g)).First();

            if (partialMatches.Count > 0)
                return partialMatches.OrderBy(g => GetDistanceToPlayer(g)).First();

            MyCubeGrid fuzzy = null;
            int bestDist = int.MaxValue;
            foreach (var entity in MyEntities.GetEntities())
            {
                if (entity is MyCubeGrid grid)
                {
                    int d = Levenshtein(Normalize(grid.DisplayName), q);
                    if (d < bestDist) { bestDist = d; fuzzy = grid; }
                }
            }
            if (fuzzy != null && bestDist <= Math.Max(2, q.Length / 4))
            {
                Dbg($"ResolveGrid: '{query}' -> '{fuzzy.DisplayName}' (dist {bestDist})");
                return fuzzy;
            }
            return null;
        }

        private static int Levenshtein(string a, string b)
        {
            int n = a.Length, m = b.Length;
            var d = new int[n + 1, m + 1];
            for (int i = 0; i <= n; i++) d[i, 0] = i;
            for (int j = 0; j <= m; j++) d[0, j] = j;
            for (int i = 1; i <= n; i++)
                for (int j = 1; j <= m; j++)
                {
                    int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                }
            return d[n, m];
        }

        // Usa la distancia al PB si está disponible, no al centro de la grilla
        private bool IsInSuitRange(VRage.Game.ModAPI.Ingame.IMyCubeGrid grid, Sandbox.ModAPI.Ingame.IMyProgrammableBlock pb = null, bool silent = false)
        {
            try
            {
                var myGrid = grid as MyCubeGrid;
                double d = GetDistanceToPlayer(myGrid, pb);
                if (d > SuitAntennaRange)
                {
                    if (!silent)
                    {
                        Dbg($"Fuera de alcance: '{grid.DisplayName}' a {d:0} m");
                        ShowChat($"Fuera de alcance ({d:0} m > {SuitAntennaRange} m)");
                    }
                    return false;
                }
                return true;
            }
            catch { return true; }
        }
    }
}
