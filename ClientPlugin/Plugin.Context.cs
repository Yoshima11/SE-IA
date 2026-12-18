using System;
using System.Collections.Generic;
using System.Text;
using Sandbox.Game.Entities;
using Sandbox.ModAPI.Ingame;

namespace ClientPlugin
{
    public partial class Plugin
    {
        private string BuildFilteredContext(MyCubeGrid grid, string userOrder)
        {
            if (grid == null) return "";
            var lower = (userOrder ?? "").ToLowerInvariant();

            var filters = new List<string>();
            if (FuzzyContains(lower, "luz") || FuzzyContains(lower, "luces") || FuzzyContains(lower, "foco") ||
                FuzzyContains(lower, "light") || FuzzyContains(lower, "spotlight"))
            { filters.Add("Light"); }
            if (FuzzyContains(lower, "temporizador") || FuzzyContains(lower, "timer")) filters.Add("Timer");
            if (FuzzyContains(lower, "conector") || FuzzyContains(lower, "connect")) filters.Add("Connector");
            if (FuzzyContains(lower, "propulsor") || FuzzyContains(lower, "thruster")) filters.Add("Thrust");
            if (FuzzyContains(lower, "giro") || FuzzyContains(lower, "gyro")) filters.Add("Gyro");
            if (FuzzyContains(lower, "bateria") || FuzzyContains(lower, "battery")) filters.Add("Battery");
            if (FuzzyContains(lower, "puerta") || FuzzyContains(lower, "door")) filters.Add("Door");
            if (FuzzyContains(lower, "piston")) filters.Add("Piston");
            if (FuzzyContains(lower, "rotor")) filters.Add("Motor");
            if (FuzzyContains(lower, "tren") || FuzzyContains(lower, "landing") || FuzzyContains(lower, "aterrizaje")) filters.Add("LandingGear");
            if (FuzzyContains(lower, "torreta") || FuzzyContains(lower, "turret") || FuzzyContains(lower, "gatling"))
            { filters.Add("Turret"); filters.Add("Gatling"); }
            if (FuzzyContains(lower, "ensamblador") || FuzzyContains(lower, "assembler") || FuzzyContains(lower, "refiner"))
                filters.Add("Production");
            if (FuzzyContains(lower, "antena") || FuzzyContains(lower, "antenna")) filters.Add("Antenna");
            if (FuzzyContains(lower, "reactor")) filters.Add("Reactor");
            if (FuzzyContains(lower, "solar")) filters.Add("Solar");
            if (FuzzyContains(lower, "cabina") || FuzzyContains(lower, "cockpit") ||
                FuzzyContains(lower, "seat") || FuzzyContains(lower, "silla"))
                filters.Add("Cockpit");
            if (FuzzyContains(lower, "programable") || FuzzyContains(lower, "programmable"))
                filters.Add("Programmable");

            bool hasSpecificTypeFilter = filters.Count > 0;
            if (!hasSpecificTypeFilter &&
                (HasExactWord(lower, "todo") || HasExactWord(lower, "todos") ||
                 HasExactWord(lower, "todas") || HasExactWord(lower, "all")))
                filters.Add("ALL");

            var nameWords = ExtractSignificantWords(lower);

            if (filters.Count == 0 && nameWords.Count == 0) return "";

            var sb = new StringBuilder();
            sb.AppendLine($"Grid: '{grid.DisplayName}'");
            sb.AppendLine("Blocks:");

            int count = 0;
            foreach (var b in grid.GetFatBlocks<MyCubeBlock>())
            {
                var tb = b as Sandbox.ModAPI.Ingame.IMyTerminalBlock;
                if (tb == null) continue;
                if (IsProtectedPb(b)) continue;

                bool match = false;
                foreach (var f in filters)
                    if (BlockMatchesFilter(b, f)) { match = true; break; }

                if (!match)
                {
                    foreach (var w in nameWords)
                    {
                        if ((tb.CustomName ?? "").IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)
                        { match = true; break; }
                    }
                }

                if (!match) continue;
                if (count >= MaxBlocksInContext) break;

                string subtype = "";
                try { subtype = b.BlockDefinition.Id.SubtypeName ?? ""; } catch { }

                string displayName = string.IsNullOrEmpty(tb.CustomName) ? subtype : tb.CustomName;
                sb.AppendLine($"- {displayName}");
                count++;
            }

            if (count == 0) return "";
            return sb.ToString();
        }

        private static bool BlockMatchesFilter(MyCubeBlock block, string filter)
        {
            switch (filter)
            {
                case "Light":
                    return block is Sandbox.ModAPI.Ingame.IMyLightingBlock
                        || block is Sandbox.ModAPI.Ingame.IMyReflectorLight;
                case "Thrust":
                    return block is Sandbox.ModAPI.Ingame.IMyThrust;
                case "Gyro":
                    return block is Sandbox.ModAPI.Ingame.IMyGyro;
                case "Battery":
                    return block is Sandbox.ModAPI.Ingame.IMyBatteryBlock;
                case "Door":
                    return block is Sandbox.ModAPI.Ingame.IMyDoor;
                case "Piston":
                    return block is Sandbox.ModAPI.Ingame.IMyPistonBase;
                case "Motor":
                    return block is Sandbox.ModAPI.Ingame.IMyMotorStator;
                case "LandingGear":
                    return block is SpaceEngineers.Game.ModAPI.Ingame.IMyLandingGear;
                case "Timer":
                    return block is SpaceEngineers.Game.ModAPI.Ingame.IMyTimerBlock;
                case "Connector":
                    return block is Sandbox.ModAPI.Ingame.IMyShipConnector;
                case "Production":
                    return block is Sandbox.ModAPI.Ingame.IMyProductionBlock;
                case "Antenna":
                    return block is Sandbox.ModAPI.Ingame.IMyRadioAntenna;
                case "Reactor":
                    return block is Sandbox.ModAPI.Ingame.IMyReactor;
                case "Solar":
                    return block is SpaceEngineers.Game.ModAPI.Ingame.IMySolarPanel;
                case "Cockpit":
                    return block is Sandbox.ModAPI.Ingame.IMyShipController;
                case "Programmable":
                    return block is Sandbox.ModAPI.Ingame.IMyProgrammableBlock;
                case "Turret":
                case "Gatling":
                    return block is Sandbox.ModAPI.Ingame.IMyLargeTurretBase
                        || block is Sandbox.ModAPI.Ingame.IMySmallGatlingGun
                        || block is Sandbox.ModAPI.Ingame.IMySmallMissileLauncher;
                case "ALL":
                    return block is Sandbox.ModAPI.Ingame.IMyFunctionalBlock;
                default:
                    string subtype = "";
                    try { subtype = block.BlockDefinition.Id.SubtypeName ?? ""; } catch { }
                    return subtype.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
            }
        }

        private static bool FuzzyContains(string text, string keyword)
        {
            if (text.Contains(keyword)) return true;
            if (keyword.Length <= 4) return false;

            var words = text.Split(new[] { ' ', ',', '.', ';', ':', '!', '?', '(', ')', '[', ']' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var w in words)
            {
                int maxLen = Math.Max(w.Length, keyword.Length);
                int minLen = Math.Min(w.Length, keyword.Length);
                if (maxLen - minLen > 3) continue;

                int dist = Levenshtein(w, keyword);
                if (keyword.Length >= 7 && dist <= 3) return true;
                if (keyword.Length >= 5 && dist <= 2) return true;
            }
            return false;
        }

        private static bool HasExactWord(string text, string word)
        {
            var words = text.Split(new[] { ' ', ',', '.', ';', ':', '!', '?', '(', ')', '[', ']' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var w in words)
                if (w.Equals(word, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static List<string> ExtractSignificantWords(string lower)
        {
            var words = lower.Split(new[] { ' ', ',', '.', ';', ':', '!', '?', '(', ')', '[', ']' }, StringSplitOptions.RemoveEmptyEntries);
            var result = new List<string>();
            foreach (var w in words)
            {
                if (w.Length < 4) continue;
                if (StopWords.Contains(w)) continue;
                result.Add(w);
            }
            return result;
        }
    }
}
