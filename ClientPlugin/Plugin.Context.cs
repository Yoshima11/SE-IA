using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Sandbox.Game.Entities;
using Sandbox.ModAPI.Ingame;
using SpaceEngineers.Game.ModAPI.Ingame;

namespace ClientPlugin
{
    public partial class Plugin
    {
        private const int MaxRelevantBlocks = 60;

        private static readonly Dictionary<string, string[]> KeywordSynonyms = new()
        {
            ["kit"] = new[] { "assembler", "survivalkit" },
            ["supervivencia"] = new[] { "assembler", "survivalkit" },
            ["deten"] = new[] { "assembler", "survivalkit", "thrust" },
            ["detener"] = new[] { "assembler", "survivalkit", "thrust" },
            ["desensambla"] = new[] { "assembler" },
            ["desensamblar"] = new[] { "assembler" },
            ["recicla"] = new[] { "assembler" },
            ["salto"] = new[] { "jump" },
            ["jump"] = new[] { "jump" },
            ["municion"] = new[] { "turret", "gatling", "missile", "rocket", "ammo", "cargo", "container" },
            ["municiones"] = new[] { "turret", "gatling", "missile", "rocket", "ammo", "cargo", "container" },
            ["placa"] = new[] { "cargo", "container", "steelplate", "inventory" },
            ["placas"] = new[] { "cargo", "container", "steelplate", "inventory" },
            ["hierro"] = new[] { "cargo", "container", "refinery", "ore" },
            ["acero"] = new[] { "cargo", "container", "steelplate" },
            ["mueve"] = new[] { "cargo", "container", "refinery", "assembler" },
            ["mover"] = new[] { "cargo", "container", "refinery", "assembler" },
            ["transfiere"] = new[] { "cargo", "container", "refinery", "assembler" },
            ["incompleto"] = new[] { "damage" },
            ["incompletos"] = new[] { "damage" },
            ["construido"] = new[] { "damage" },
            ["construidos"] = new[] { "damage" },
            ["reparar"] = new[] { "damage" },
            ["soldar"] = new[] { "damage" },
            ["averiado"] = new[] { "damage" },
            ["averiados"] = new[] { "damage" },
            ["presurizada"] = new[] { "vent", "oxygen" },
            ["presurizado"] = new[] { "vent", "oxygen" },
            ["despresurizada"] = new[] { "vent", "oxygen" },
            ["fuga"] = new[] { "vent", "oxygen" },
            ["daño"] = new[] { "damage" },
            ["daños"] = new[] { "damage" },
            ["dañado"] = new[] { "damage" },
            ["dañados"] = new[] { "damage" },
            ["roto"] = new[] { "damage" },
            ["rotos"] = new[] { "damage" },
            ["solar"] = new[] { "solar" },
            ["solares"] = new[] { "solar" },
            ["panel"] = new[] { "solar", "lcd", "textpanel", "button" },
            ["paneles"] = new[] { "solar", "lcd", "textpanel", "button" },
            ["boton"] = new[] { "button" },
            ["botones"] = new[] { "button" },
            ["detector"] = new[] { "detector", "ore" },
            ["mineral"] = new[] { "refinery", "detector", "ore" },
            ["minerales"] = new[] { "refinery", "detector", "ore" },
            ["turbina"] = new[] { "wind", "turbine" },
            ["turbinas"] = new[] { "wind", "turbine" },
            ["eolica"] = new[] { "wind", "turbine" },
            ["eolicas"] = new[] { "wind", "turbine" },
            ["viento"] = new[] { "wind", "turbine" },
            ["uranio"] = new[] { "reactor", "cargo" },
            ["consumo"] = new[] { "battery", "reactor", "solar", "wind", "hydrogenengine" },
            ["potencia"] = new[] { "battery", "reactor", "solar", "wind", "hydrogenengine" },
            ["recarga"] = new[] { "battery" },
            ["descarga"] = new[] { "battery" },
            ["gas"] = new[] { "tank", "hydrogen", "oxygen", "generator", "vent" },
            ["gases"] = new[] { "tank", "hydrogen", "oxygen", "generator", "vent" },
            ["h2"] = new[] { "hydrogen", "tank", "engine", "generator" },
            ["o2"] = new[] { "oxygen", "tank", "generator", "vent" },
            ["hielo"] = new[] { "generator", "oxygen", "hydrogen" },
            ["generador"] = new[] { "generator", "hydrogenengine", "reactor" },
            ["ventilacion"] = new[] { "vent" },
            ["presurizacion"] = new[] { "vent" },
            ["aire"] = new[] { "vent", "oxygen" },
            ["produccion"] = new[] { "refinery", "assembler", "generator" },
            ["refinerias"] = new[] { "refinery" },
            ["ensambladores"] = new[] { "assembler" },
            ["cola"] = new[] { "assembler", "refinery" },
            ["lingotes"] = new[] { "refinery", "cargo" },
            ["componentes"] = new[] { "assembler", "cargo" },
            ["contenedor"] = new[] { "cargo", "container" },
            ["contenedores"] = new[] { "cargo", "container" },
            ["carga"] = new[] { "cargo", "container", "inventory" },
            ["inventario"] = new[] { "cargo", "container" },
            ["luz"] = new[] { "light", "spotlight", "reflector", "interior" },
            ["luces"] = new[] { "light", "spotlight", "reflector", "interior" },
            ["foco"] = new[] { "spotlight", "reflector", "light" },
            ["focos"] = new[] { "spotlight", "reflector", "light" },
            ["bateria"] = new[] { "battery" },
            ["baterias"] = new[] { "battery" },
            ["energia"] = new[] { "battery", "reactor", "solar", "hydrogenengine" },
            ["reactor"] = new[] { "reactor" },
            ["propulsor"] = new[] { "thrust" },
            ["propulsores"] = new[] { "thrust" },
            ["motor"] = new[] { "thrust", "hydrogenengine", "motor", "rotor" },
            ["motores"] = new[] { "thrust", "hydrogenengine" },
            ["giroscopio"] = new[] { "gyro" },
            ["giroscopios"] = new[] { "gyro" },
            ["puerta"] = new[] { "door", "airtight", "hangar", "gate" },
            ["puertas"] = new[] { "door", "airtight", "hangar", "gate" },
            ["compuerta"] = new[] { "door", "airtight", "hangar" },
            ["conector"] = new[] { "connector" },
            ["conectores"] = new[] { "connector" },
            ["piston"] = new[] { "piston" },
            ["pistones"] = new[] { "piston" },
            ["rotor"] = new[] { "rotor", "motor", "stator" },
            ["bisagra"] = new[] { "hinge" },
            ["bisagras"] = new[] { "hinge" },
            ["torreta"] = new[] { "turret", "gatling", "missile", "rocket", "autocannon", "artillery" },
            ["torretas"] = new[] { "turret", "gatling", "missile", "rocket", "autocannon", "artillery" },
            ["arma"] = new[] { "turret", "gatling", "missile", "rocket", "railgun", "cannon" },
            ["armas"] = new[] { "turret", "gatling", "missile", "rocket", "railgun", "cannon" },
            ["tren"] = new[] { "landing", "gear", "magplate" },
            ["aterrizaje"] = new[] { "landing", "gear", "magplate" },
            ["tanque"] = new[] { "tank", "hydrogen", "oxygen" },
            ["hidrogeno"] = new[] { "hydrogen", "tank" },
            ["oxigeno"] = new[] { "oxygen", "tank", "vent" },
            ["refineria"] = new[] { "refinery" },
            ["ensamblador"] = new[] { "assembler" },
            ["fabrica"] = new[] { "assembler" },
            ["fabricar"] = new[] { "assembler" },
            ["antena"] = new[] { "antenna", "beacon" },
            ["baliza"] = new[] { "beacon" },
            ["temporizador"] = new[] { "timer" },
            ["timer"] = new[] { "timer" },
            ["pantalla"] = new[] { "lcd", "panel", "textpanel" },
            ["lcd"] = new[] { "lcd", "panel", "textpanel" },
            ["taladro"] = new[] { "drill" },
            ["taladros"] = new[] { "drill" },
            ["soldador"] = new[] { "welder" },
            ["amoladora"] = new[] { "grinder" },
        };

        private string BuildBlocksList(MyCubeGrid grid, string order = "")
        {
            if (grid == null) return "";

            var searchTerms = ExtractSearchTerms(order);
            var scored = new List<(int score, string line)>();
            var groups = GetGridGroups(grid);
            if (groups.Count > 0)
            {
                bool mentionsGroup = RemoveAccents(order.ToLowerInvariant()).Contains("grupo");
                var tmpBlocks = new List<IMyTerminalBlock>();

                foreach (var grp in groups)
                {
                    if (grp == null || string.IsNullOrEmpty(grp.Name)) continue;
                    string grpLower = RemoveAccents(grp.Name.ToLowerInvariant());

                    int score = 0;
                    if (searchTerms.Count > 0)
                    {
                        foreach (var term in searchTerms)
                        {
                            if (grpLower == term) score += 15;
                            else if (grpLower.Contains(term)) score += 6;
                        }
                        if (score > 0 && mentionsGroup)
                            score += 15;
                    }
                    else
                    {
                        score = 3;
                    }

                    if (searchTerms.Count == 0 || score > 0)
                    {
                        tmpBlocks.Clear();
                        grp.GetBlocks(tmpBlocks);
                        scored.Add((score, $"- {grp.Name} [Group|{tmpBlocks.Count} blocks]"));
                    }
                }
            }

            bool asksPower = searchTerms.Count == 0 || searchTerms.Contains("battery") || searchTerms.Contains("reactor") ||
                             searchTerms.Contains("solar") || searchTerms.Contains("wind");
            if (asksPower)
            {
                float totalOut = 0f, totalMax = 0f, totalIn = 0f;
                foreach (var b in GetConstructBlocks(grid))
                {
                    if (b is IMyBatteryBlock bat)
                    {
                        totalOut += bat.CurrentOutput;
                        totalMax += bat.MaxOutput;
                        totalIn += bat.CurrentInput;
                    }
                    else if (b is IMyPowerProducer prod)
                    {
                        totalOut += prod.CurrentOutput;
                        totalMax += prod.MaxOutput;
                    }
                }
                if (totalMax > 0f)
                    scored.Add((20, $"- Red Eléctrica [PowerSummary|Output:{totalOut:0.00}/{totalMax:0.00}MW|BatteryChargeIn:{totalIn:0.00}MW]"));
            }

            bool hasTypeFilter = BlockMatchesTypeFilterForTerms(searchTerms);

            foreach (var b in GetConstructBlocks(grid))
            {
                var tb = b as IMyTerminalBlock;
                if (tb == null || IsProtectedPb(b)) continue;

                if (hasTypeFilter && !BlockMatchesTypeFilter(b, searchTerms)) continue;

                string subtype = "";
                try { subtype = b.BlockDefinition.Id.SubtypeName ?? ""; } catch { }
                string name = string.IsNullOrEmpty(tb.CustomName) ? subtype : tb.CustomName;

                string nameLower = RemoveAccents(name.ToLowerInvariant());
                string subLower = subtype.ToLowerInvariant();

                int score = 0;
                if (searchTerms.Count > 0)
                {
                    foreach (var term in searchTerms)
                    {
                        if (nameLower == term) score += 25;
                        else if (term.Contains(" ") && nameLower.Contains(term)) score += 20;
                        else if (nameLower.Contains(term)) score += 6;
                        if (subLower.Contains(term)) score += 4;
                    }
                }
                else
                {
                    if (b is IMyBatteryBlock || b is IMyPowerProducer || b is IMyGasTank || b is IMyProductionBlock || b is IMyShipConnector || b is IMyDoor)
                        score = 2;
                }

                bool isDamaged = b.SlimBlock != null && !b.SlimBlock.IsFullIntegrity;
                if (searchTerms.Contains("damage") && isDamaged)
                    score += 20;

                if (searchTerms.Count > 0 && score == 0) continue;

                string state = GetCompactBlockState(b, subtype);
                scored.Add((score, $"- {name} [{state}]"));
            }

            if (scored.Count == 0 && searchTerms.Count == 0)
            {
                foreach (var b in GetConstructBlocks(grid))
                {
                    var tb = b as IMyTerminalBlock;
                    if (tb == null || IsProtectedPb(b)) continue;
                    string subtype = "";
                    try { subtype = b.BlockDefinition.Id.SubtypeName ?? ""; } catch { }
                    string name = string.IsNullOrEmpty(tb.CustomName) ? subtype : tb.CustomName;
                    scored.Add((1, $"- {name} [{GetCompactBlockState(b, subtype)}]"));
                    if (scored.Count >= 10) break;
                }
            }

            var topLines = scored
                .OrderByDescending(x => x.score)
                .Take(MaxRelevantBlocks)
                .Select(x => x.line);

            var sb = new StringBuilder();
            foreach (var line in topLines)
                sb.AppendLine(line);

            return sb.ToString();
        }

        private static List<IMyBlockGroup> GetGridGroups(MyCubeGrid grid)
        {
            var groups = new List<IMyBlockGroup>();
            if (grid == null || Sandbox.ModAPI.MyAPIGateway.TerminalActionsHelper == null) return groups;

            var termSys = Sandbox.ModAPI.MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(grid);
            termSys?.GetBlockGroups(groups);
            return groups;
        }

        private static HashSet<string> ExtractSearchTerms(string order)
        {
            var terms = new HashSet<string>();
            if (string.IsNullOrWhiteSpace(order)) return terms;

            var cleaned = RemoveAccents(order.ToLowerInvariant());
            var tokens = cleaned.Split(new[] { ' ', ',', '.', '?', '¿', '!', '¡', ':', ';', '"', '\'' }, StringSplitOptions.RemoveEmptyEntries);

            for (int i = 0; i < tokens.Length; i++)
            {
                var tok = tokens[i];
                if (tok.Length < 3 || StopWords.Contains(tok)) continue;
                terms.Add(tok);

                // Capturar sufijos cortos de 1-2 caracteres (ej. "contenedor a", "foco 2", "piston 1")
                if (i + 1 < tokens.Length && tokens[i + 1].Length <= 2 && !StopWords.Contains(tokens[i + 1]))
                {
                    terms.Add($"{tok} {tokens[i + 1]}");
                }

                if (KeywordSynonyms.TryGetValue(tok, out var syns))
                {
                    foreach (var s in syns) terms.Add(s);
                }
            }
            return terms;
        }

        private static string GetCompactBlockState(MyCubeBlock b, string subtype)
        {
            string state = GetBaseBlockState(b, subtype);
            if (b.SlimBlock != null && !b.SlimBlock.IsFullIntegrity)
            {
                float hp = (b.SlimBlock.Integrity / b.SlimBlock.MaxIntegrity) * 100f;
                string status = b.IsFunctional ? "DAMAGED" : "BROKEN/INCOMPLETE";
                state += $"|{status}(Integrity:{hp:0}%)";
            }
            return state;
        }

        private static string GetBaseBlockState(MyCubeBlock b, string subtype)
        {
            if (b is IMyLightingBlock light)
            {
                var c = light.Color;
                float r = c.R / 255f, g = c.G / 255f, bl = c.B / 255f;
                string blink = light.BlinkIntervalSeconds > 0f
                    ? $"Blink:{light.BlinkIntervalSeconds:0.##}s"
                    : "Blink:0";
                return $"Light|{(light.Enabled ? "ON" : "OFF")}|Color:{r:0.##},{g:0.##},{bl:0.##}|Intensity:{light.Intensity:0.##}|Radius:{light.Radius:0.##}|{blink}";
            }

            if (b is IMyThrust thrust)
            {
                string over = thrust.ThrustOverridePercentage > 0f
                    ? $"Override:{(thrust.ThrustOverridePercentage * 100f):0}%"
                    : "Override:0%";
                return $"Thrust|{(thrust.Enabled ? "ON" : "OFF")}|{over}";
            }

            if (b is IMyPistonBase piston)
            {
                return $"Piston|{(piston.Enabled ? "ON" : "OFF")}|Vel:{piston.Velocity:0.##}|Pos:{piston.CurrentPosition:0.##}|Limits:{piston.MinLimit:0.##}-{piston.MaxLimit:0.##}";
            }

            if (b is IMyMotorStator rotor)
            {
                bool isHinge = subtype.IndexOf("Hinge", StringComparison.OrdinalIgnoreCase) >= 0;
                string kind = isHinge ? "Hinge" : "Rotor";
                return $"{kind}|Angle:{rotor.Angle:0.##}|Lock:{(rotor.RotorLock ? "True" : "False")}|Torque:{rotor.Torque:0.##}";
            }

            if (b is IMyDoor door)
            {
                return $"Door|{door.Status}|Open:{(door.OpenRatio * 100f):0}%";
            }

            if (b is IMyShipConnector conn)
            {
                return $"Connector|{conn.Status}";
            }

            if (b is IMyLandingGear gear)
            {
                return $"LandingGear|{(gear.IsLocked ? "Locked" : "Unlocked")}|AutoLock:{(gear.AutoLock ? "True" : "False")}";
            }

            if (b is IMyGasTank tank)
            {
                string gasType = subtype.IndexOf("Hydrogen", StringComparison.OrdinalIgnoreCase) >= 0 ? "H2Tank" : "O2Tank";
                return $"{gasType}|{(tank.FilledRatio * 100f):0}%|{(tank.Enabled ? "ON" : "OFF")}|Stockpile:{(tank.Stockpile ? "True" : "False")}";
            }

            if (b is IMyBatteryBlock batt)
            {
                float pct = batt.MaxStoredPower > 0f ? (batt.CurrentStoredPower / batt.MaxStoredPower) * 100f : 0f;
                return $"Battery|{pct:0}%|{batt.ChargeMode}|In:{batt.CurrentInput:0.##}MW|Out:{batt.CurrentOutput:0.##}MW";
            }

            if (b is IMyReactor reactor)
            {
                return $"Reactor|{(reactor.Enabled ? "ON" : "OFF")}|Out:{reactor.CurrentOutput:0.##}/{reactor.MaxOutput:0.##}MW";
            }

            if (b is IMySolarPanel solar)
            {
                return $"SolarPanel|Out:{solar.CurrentOutput * 1000f:0}/{solar.MaxOutput * 1000f:0}kW";
            }

            if (b is IMyPowerProducer powerProd)
            {
                string kind = subtype.IndexOf("Wind", StringComparison.OrdinalIgnoreCase) >= 0 ? "WindTurbine"
                            : subtype.IndexOf("Hydrogen", StringComparison.OrdinalIgnoreCase) >= 0 ? "H2Engine"
                            : "Generator";
                string st = (b is IMyFunctionalBlock fn && !fn.Enabled) ? "OFF" : "ON";
                return $"{kind}|{st}|Out:{powerProd.CurrentOutput:0.##}/{powerProd.MaxOutput:0.##}MW";
            }

            if (b is IMyRefinery refinery)
            {
                string status = !refinery.Enabled ? "OFF" : (refinery.IsProducing ? "Refining" : "Idle");
                return $"Refinery|{status}";
            }

            if (b is IMyAssembler assembler)
            {
                string status = !assembler.Enabled ? "OFF" : (assembler.IsProducing ? "Building" : "Idle");
                string mode = assembler.Mode == MyAssemblerMode.Disassembly ? "|Disassemble" : "|Assemble";
                return $"Assembler|{status}{mode}";
            }

            if (b is IMyGasGenerator gen)
            {
                return $"O2H2Gen|{(gen.Enabled ? "ON" : "OFF")}";
            }

            if (b is IMyAirVent vent)
            {
                if (!vent.CanPressurize)
                    return $"AirVent|Leak|{(vent.Enabled ? "ON" : "OFF")}";
                string mode = vent.Depressurize ? "Depressurize" : "Pressurize";
                return $"AirVent|{(vent.GetOxygenLevel() * 100f):0}%|{mode}|CanPressurize:True";
            }

            if (b is IMyCargoContainer && b.HasInventory)
            {
                var inv = b.GetInventory(0);
                if (inv != null)
                {
                    float maxVol = (float)inv.MaxVolume;
                    float curVol = (float)inv.CurrentVolume;
                    float pct = maxVol > 0f ? (curVol / maxVol) * 100f : 0f;
                    return $"Cargo|{pct:0}%|Vol:{curVol * 1000f:0}/{maxVol * 1000f:0}L";
                }
            }

            if (b is IMyOreDetector detector)
            {
                return $"OreDetector|{(detector.Enabled ? "ON" : "OFF")}";
            }

            if (b is IMyButtonPanel btn)
            {
                return $"ButtonPanel|{(btn.AnyoneCanUse ? "Public" : "Restricted")}";
            }

            if (b is IMyFunctionalBlock func)
            {
                string st = !b.IsFunctional ? "BROKEN" : (func.Enabled ? "ON" : "OFF");
                string shortType = string.IsNullOrEmpty(subtype) ? "Block" : subtype;
                return $"{shortType}|{st}";
            }

            return string.IsNullOrEmpty(subtype) ? "Terminal" : subtype;
        }

        private static bool BlockMatchesTypeFilterForTerms(HashSet<string> searchTerms)
        {
            return searchTerms.Contains("light") || searchTerms.Contains("luz") || searchTerms.Contains("foco") ||
                   searchTerms.Contains("piston") ||
                   searchTerms.Contains("rotor") ||
                   searchTerms.Contains("hinge") ||
                   searchTerms.Contains("door") || searchTerms.Contains("puerta") ||
                   searchTerms.Contains("connector") || searchTerms.Contains("conector") ||
                   searchTerms.Contains("thrust") || searchTerms.Contains("propulsor") ||
                   searchTerms.Contains("battery") || searchTerms.Contains("bateria") ||
                   searchTerms.Contains("tank") || searchTerms.Contains("tanque") ||
                   searchTerms.Contains("reactor") ||
                   searchTerms.Contains("solar") ||
                   searchTerms.Contains("turret") || searchTerms.Contains("torreta") ||
                   searchTerms.Contains("gear") || searchTerms.Contains("tren") ||
                   searchTerms.Contains("assembler") || searchTerms.Contains("ensamblador") ||
                   searchTerms.Contains("refinery") || searchTerms.Contains("refineria") ||
                   searchTerms.Contains("cargo") || searchTerms.Contains("contenedor");
        }

        private static bool BlockMatchesTypeFilter(MyCubeBlock b, HashSet<string> searchTerms)
        {
            if (searchTerms.Contains("light") || searchTerms.Contains("luz") || searchTerms.Contains("foco"))
                return b is IMyLightingBlock;
            if (searchTerms.Contains("piston"))
                return b is IMyPistonBase;
            if (searchTerms.Contains("rotor") || searchTerms.Contains("hinge"))
                return b is IMyMotorStator;
            if (searchTerms.Contains("door") || searchTerms.Contains("puerta"))
                return b is IMyDoor;
            if (searchTerms.Contains("connector") || searchTerms.Contains("conector"))
                return b is IMyShipConnector;
            if (searchTerms.Contains("thrust") || searchTerms.Contains("propulsor"))
                return b is IMyThrust;
            if (searchTerms.Contains("gyro") || searchTerms.Contains("giroscopio"))
                return b is IMyGyro;
            if (searchTerms.Contains("battery") || searchTerms.Contains("bateria"))
                return b is IMyBatteryBlock;
            if (searchTerms.Contains("tank") || searchTerms.Contains("tanque"))
                return b is IMyGasTank;
            if (searchTerms.Contains("reactor"))
                return b is IMyReactor || b is IMyPowerProducer;
            if (searchTerms.Contains("solar"))
                return b is IMySolarPanel;
            if (searchTerms.Contains("turret") || searchTerms.Contains("torreta") ||
                searchTerms.Contains("gatling") || searchTerms.Contains("missile") || searchTerms.Contains("rocket"))
                return b is IMyLargeTurretBase || b is IMySmallGatlingGun || b is IMySmallMissileLauncher;
            if (searchTerms.Contains("gear") || searchTerms.Contains("tren"))
                return b is IMyLandingGear;
            if (searchTerms.Contains("assembler") || searchTerms.Contains("ensamblador"))
                return b is IMyAssembler;
            if (searchTerms.Contains("refinery") || searchTerms.Contains("refineria"))
                return b is IMyRefinery;
            if (searchTerms.Contains("cargo") || searchTerms.Contains("contenedor"))
                return b is IMyCargoContainer;
            if (searchTerms.Contains("drill") || searchTerms.Contains("taladro"))
                return b is IMyShipDrill;
            if (searchTerms.Contains("welder") || searchTerms.Contains("soldador"))
                return b is IMyShipWelder;
            if (searchTerms.Contains("grinder") || searchTerms.Contains("amoladora"))
                return b is IMyShipGrinder;
            if (searchTerms.Contains("timer") || searchTerms.Contains("temporizador"))
                return b is IMyTimerBlock;
            if (searchTerms.Contains("vent") || searchTerms.Contains("ventilador"))
                return b is IMyAirVent;
            if (searchTerms.Contains("lcd") || searchTerms.Contains("pantalla"))
                return b is IMyTextPanel;
            if (searchTerms.Contains("antenna") || searchTerms.Contains("antena"))
                return b is IMyRadioAntenna;
            if (searchTerms.Contains("beacon") || searchTerms.Contains("baliza"))
                return b is IMyBeacon;
            if (searchTerms.Contains("generator") || searchTerms.Contains("generador"))
                return b is IMyGasGenerator;
            return true;
        }

        private static string RemoveAccents(string text)
        {
            return text
                .Replace('á', 'a').Replace('é', 'e').Replace('í', 'i')
                .Replace('ó', 'o').Replace('ú', 'u').Replace('ü', 'u');
        }

        private static IEnumerable<MyCubeBlock> GetConstructBlocks(MyCubeGrid mainGrid)
        {
            if (mainGrid == null) yield break;

            var group = MyCubeGridGroups.Static?.Mechanical?.GetGroup(mainGrid);
            if (group == null)
            {
                foreach (var b in mainGrid.GetFatBlocks<MyCubeBlock>())
                    yield return b;
                yield break;
            }

            foreach (var node in group.Nodes)
            {
                var subGrid = node.NodeData;
                if (subGrid == null) continue;
                foreach (var b in subGrid.GetFatBlocks<MyCubeBlock>())
                    yield return b;
            }
        }
    }
}
