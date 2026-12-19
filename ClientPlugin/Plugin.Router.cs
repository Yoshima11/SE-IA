using System;
using System.Collections.Generic;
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

        private (Sandbox.ModAPI.Ingame.IMyProgrammableBlock pb, MyCubeGrid grid) FindTarget(string targetGrid, bool silent = false)
        {
            var candidates = new List<(Sandbox.ModAPI.Ingame.IMyProgrammableBlock pb, MyCubeGrid grid)>();
            try
            {
                foreach (var entity in MyEntities.GetEntities())
                {
                    if (entity is MyCubeGrid grid)
                    {
                        foreach (var block in grid.GetFatBlocks<MyCubeBlock>())
                        {
                            if (block is Sandbox.ModAPI.Ingame.IMyProgrammableBlock pb &&
                                (pb.CustomName ?? "").IndexOf(PbName, StringComparison.OrdinalIgnoreCase) >= 0)
                                candidates.Add((pb, grid));
                        }
                    }
                }
            }
            catch (Exception ex) { if (!silent) Dbg("ERROR FindTarget: " + ex); return (null, null); }

            if (candidates.Count == 0) { if (!silent) Dbg("FindTarget: ningún PB con " + PbName); return (null, null); }

            if (!string.IsNullOrEmpty(targetGrid))
            {
                var grid = ResolveGrid(targetGrid);
                if (grid == null) { if (!silent) Dbg($"FindTarget: grid '{targetGrid}' no resuelta"); return (null, null); }
                foreach (var c in candidates)
                    if (c.grid == grid) return c;
                if (!silent) Dbg($"FindTarget: grid '{grid.DisplayName}' no tiene PB");
                return (null, null);
            }

            var controlled = MySession.Static?.LocalHumanPlayer?.Controller?.ControlledEntity?.Entity as MyCubeGrid;
            if (controlled != null)
                foreach (var c in candidates)
                    if (c.grid == controlled) { if (!silent) Dbg($"FindTarget: auto -> pilotada '{c.grid.DisplayName}'"); return c; }

            var player = MySession.Static?.LocalHumanPlayer?.Character;
            if (player != null)
            {
                var pos = player.WorldMatrix.Translation;
                (Sandbox.ModAPI.Ingame.IMyProgrammableBlock pb, MyCubeGrid grid) nearest = (null, null);
                double best = double.MaxValue;
                foreach (var c in candidates)
                {
                    double d = Vector3D.Distance(pos, c.grid.WorldMatrix.Translation);
                    if (d <= SuitAntennaRange && d < best) { best = d; nearest = c; }
                }
                if (nearest.pb != null) { if (!silent) Dbg($"FindTarget: auto -> PB más cercano ({best:0} m)"); return nearest; }
            }

            if (!silent) Dbg($"FindTarget: auto -> primero '{candidates[0].grid.DisplayName}'");
            return candidates[0];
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

            MyCubeGrid best = null;
            int bestLen = 0;
            int matches = 0;

            foreach (var entity in MyEntities.GetEntities())
            {
                if (entity is MyCubeGrid grid)
                {
                    var name = Normalize(grid.DisplayName);
                    if (name == q) return grid;
                    if (name.Contains(q))
                    {
                        matches++;
                        if (q.Length > bestLen) { best = grid; bestLen = q.Length; }
                    }
                }
            }

            if (best != null)
            {
                if (matches > 1) Dbg($"ResolveGrid: '{query}' coincide con {matches} grids, uso '{best.DisplayName}'");
                return best;
            }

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

        private bool IsInSuitRange(VRage.Game.ModAPI.Ingame.IMyCubeGrid grid, bool silent = false)
        {
            try
            {
                var player = MySession.Static?.LocalHumanPlayer?.Character;
                if (player == null) return true;
                double d = Vector3D.Distance(player.WorldMatrix.Translation, grid.WorldMatrix.Translation);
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
