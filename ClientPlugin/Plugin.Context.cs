using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Sandbox.Game.Entities;
using Sandbox.ModAPI.Ingame;
using SpaceEngineers.Game.ModAPI.Ingame;
using VRage.Game.ModAPI;
using VRage.Game.ModAPI.Ingame;

namespace ClientPlugin
{
    public partial class Plugin
    {
        private const int MaxBlocksInFilteredContext = 60;
        private const int MaxBlocksInFullContext = 80;

        // Mapa código -> nombre real, poblado en BuildBlocksList y usado por el Executor
        private readonly HashSet<long> _allowedMechanicalBlockIds = new();
        private readonly Dictionary<string, string> _blockCodeMap = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, long> _blockCodeToId = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, long> _blockNameToId = new(StringComparer.OrdinalIgnoreCase);
        private string _currentAutoMode = "NONE";

        private static readonly string[] KnownTerminalProperties =
        {
            "Name", "ShowOnHUD", "ShowInTerminal", "ShowInInventory", "ShowInToolbarConfig", "OnOff",
            "Intensity", "Color", "Falloff", "Radius", "Range", "BlinkIntervalSeconds", "BlinkLength", "BlinkOffset",
            "ThrustOverridePercentage", "Pitch", "Yaw", "Roll", "GyroOverride",
            "Velocity", "MaxVelocity", "MinLimit", "MaxLimit",
            "Angle", "RotorLock", "LowerLimitDeg", "UpperLimitDeg", "Torque", "BrakingTorque",
            "Open", "AutoLock", "Lock", "Stockpile", "ChargeMode", "Depressurize", "RepeatMode",
            "EnableIdleMovement", "ThrowOut", "CollectAll",
            "FontSize", "FontColor", "Font", "TextPaddingSlider", "BackgroundColor", "Content"
        };

        private static readonly Dictionary<string, string[]> KeywordSynonyms = new()
        {
            ["cola"] = new[] { "assembler", "refinery" },
            ["encola"] = new[] { "assembler" },
            ["encolar"] = new[] { "assembler" },
            ["cabina"] = new[] { "cockpit", "seat" },
            ["cabinas"] = new[] { "cockpit", "seat" },
            ["asiento"] = new[] { "cockpit", "seat" },
            ["asientos"] = new[] { "cockpit", "seat" },
            ["taquilla"] = new[] { "locker", "armory", "cargo", "inventory" },
            ["armario"] = new[] { "locker", "armory", "cargo", "inventory" },
            ["ventilador"] = new[] { "vent" },
            ["ventiladores"] = new[] { "vent" },
            ["respiradero"] = new[] { "vent" },
            ["respiraderos"] = new[] { "vent" },
            ["despresurizar"] = new[] { "vent" },
            ["presurizar"] = new[] { "vent" },
            ["tanque"] = new[] { "tank", "hydrogen", "oxygen" },
            ["tanques"] = new[] { "tank", "hydrogen", "oxygen" },
            ["municion"] = new[] { "turret", "gatling", "missile", "rocket", "ammo", "cargo", "container" },
            ["municiones"] = new[] { "turret", "gatling", "missile", "rocket", "ammo", "cargo", "container" },
            ["placa"] = new[] { "cargo", "container", "steelplate", "inventory" },
            ["placas"] = new[] { "cargo", "container", "steelplate", "inventory" },
            ["hierro"] = new[] { "cargo", "container", "refinery", "ore" },
            ["acero"] = new[] { "cargo", "container", "steelplate" },
            ["incompleto"] = new[] { "damage" },
            ["incompletos"] = new[] { "damage" },
            ["construido"] = new[] { "damage" },
            ["construidos"] = new[] { "damage" },
            ["reparar"] = new[] { "damage" },
            ["soldar"] = new[] { "damage", "welder" },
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
            ["uranio"] = new[] { "reactor" },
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
            ["refineria"] = new[] { "refinery" },
            ["ensamblador"] = new[] { "assembler" },
            ["fabrica"] = new[] { "assembler" },
            ["fabricar"] = new[] { "assembler" },
            ["construye"] = new[] { "assembler" },
            ["construir"] = new[] { "assembler" },
            ["desensambla"] = new[] { "assembler" },
            ["desensamblar"] = new[] { "assembler" },
            ["recicla"] = new[] { "assembler" },
            ["reciclar"] = new[] { "assembler" },
            ["lingotes"] = new[] { "refinery" },
            ["componentes"] = new[] { "assembler" },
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
            ["compuertas"] = new[] { "door", "airtight", "hangar", "gate" },
            ["hangar"] = new[] { "door", "airtight", "hangar", "gate" },
            ["porton"] = new[] { "door", "airtight", "hangar", "gate" },
            ["portones"] = new[] { "door", "airtight", "hangar", "gate" },
            ["conector"] = new[] { "connector" },
            ["conectores"] = new[] { "connector" },
            ["piston"] = new[] { "piston" },
            ["pistones"] = new[] { "piston" },
            ["rotor"] = new[] { "rotor", "motor", "stator" },
            ["rotores"] = new[] { "rotor", "motor", "stator" },
            ["bisagra"] = new[] { "hinge" },
            ["bisagras"] = new[] { "hinge" },
            ["torreta"] = new[] { "turret", "gatling", "missile", "rocket", "autocannon", "artillery" },
            ["torretas"] = new[] { "turret", "gatling", "missile", "rocket", "autocannon", "artillery" },
            ["arma"] = new[] { "turret", "gatling", "missile", "rocket", "railgun", "cannon" },
            ["armas"] = new[] { "turret", "gatling", "missile", "rocket", "railgun", "cannon" },
            ["tren"] = new[] { "landing", "gear", "magplate" },
            ["aterrizaje"] = new[] { "landing", "gear", "magplate" },
            ["trenes"] = new[] { "landing", "gear", "magplate" },
            ["placa magnetica"] = new[] { "landing", "gear", "magplate" },
            ["magnetica"] = new[] { "landing", "gear", "magplate" },
            ["magneticas"] = new[] { "landing", "gear", "magplate" },
            ["pata"] = new[] { "landing", "gear", "magplate" },
            ["patas"] = new[] { "landing", "gear", "magplate" },
            ["ancla"] = new[] { "landing", "gear", "magplate" },
            ["hidrogeno"] = new[] { "hydrogen", "tank" },
            ["oxigeno"] = new[] { "oxygen", "tank", "vent" },
            ["antena"] = new[] { "antenna", "beacon" },
            ["baliza"] = new[] { "beacon" },
            ["temporizador"] = new[] { "timer" },
            ["timer"] = new[] { "timer" },
            ["pantalla"] = new[] { "lcd", "panel", "textpanel" },
            ["lcd"] = new[] { "lcd", "panel", "textpanel" },
            ["taladro"] = new[] { "drill" },
            ["taladros"] = new[] { "drill" },
            ["soldador"] = new[] { "welder" },
            ["soldadores"] = new[] { "welder" },
            ["amoladora"] = new[] { "grinder" },
            ["amoladoras"] = new[] { "grinder" },
        };

        private string BuildBlocksList(MyCubeGrid grid, string order = "")
        {
            _blockCodeMap.Clear();
            _blockCodeToId.Clear();
            _blockNameToId.Clear();
            if (grid == null) return "";

            var searchTerms = ExtractSearchTerms(order);
            bool hasTypeFilter = HasTypeFilter(searchTerms);
            var allBlocks = GetConstructBlocks(grid).ToList();

            var pbVisibleIds = GetPbVisibleBlockIds(grid);
            if (pbVisibleIds != null && pbVisibleIds.Count > 0)
            {
                int before = allBlocks.Count;
                allBlocks = allBlocks.Where(b => pbVisibleIds.Contains(b.EntityId)).ToList();
                Dbg($"[context] PB-visible filter: {before} -> {allBlocks.Count} blocks");
            }

            // 1. GridSummary compacto (incluye Alt y AutoMode para que el LLM razone sobre vuelo/navegación)
            var sb = new StringBuilder();
            sb.AppendLine(BuildGridSummary(allBlocks));

            // 2. Grupos
            var groups = GetGridGroups(grid);
            if (groups.Count > 0)
            {
                bool asksForGroup = searchTerms.Contains("grupo") || searchTerms.Contains("grupos");
                var groupLines = new List<string>();
                var tmp = new List<IMyTerminalBlock>();
                foreach (var grp in groups)
                {
                    if (grp == null || string.IsNullOrEmpty(grp.Name)) continue;
                    string grpLower = RemoveAccents(grp.Name.ToLowerInvariant());
                    bool groupMatches = asksForGroup || !hasTypeFilter || searchTerms.Any(t => grpLower.Contains(t));
                    if (!groupMatches) continue;
                    tmp.Clear();
                    grp.GetBlocks(tmp);
                    groupLines.Add($"- {grp.Name} [Group|{tmp.Count}]");
                }
                if (groupLines.Count > 0)
                {
                    sb.AppendLine("Groups:");
                    foreach (var l in groupLines) sb.AppendLine(l);
                }
            }

            // 3. Bloques
            var selected = new List<MyCubeBlock>();
            if (hasTypeFilter)
            {
                var matched = new List<(int score, MyCubeBlock block)>();
                foreach (var b in allBlocks)
                {
                    if (b is IMyTerminalBlock tb && IsProtectedPb(b)) continue;
                    bool isAnchored = (b is IMyLandingGear lg && lg.IsLocked) ||
                                      (b is IMyShipConnector sc && sc.Status == MyShipConnectorStatus.Connected);
                    if (isAnchored || BlockMatchesTypeFilter(b, searchTerms))
                        matched.Add((ScoreBlockForContext(b, searchTerms) + (isAnchored ? 20 : 0), b));
                }

                selected = matched.OrderByDescending(x => x.score)
                                  .Take(MaxBlocksInFilteredContext)
                                  .Select(x => x.block)
                                  .ToList();
            }
            else
            {
                var scored = new List<(int score, MyCubeBlock block)>();
                foreach (var b in allBlocks)
                {
                    if (b is IMyTerminalBlock tb && IsProtectedPb(b)) continue;
                    int score = ScoreBlockForContext(b, searchTerms);
                    scored.Add((score: score, block: b));
                }
                selected = scored.OrderByDescending(x => x.score)
                                 .Take(MaxBlocksInFullContext)
                                 .Select(x => x.block)
                                 .ToList();
            }

            if (selected.Count > 0)
            {
                sb.AppendLine("Blocks:");
                int idx = 1;
                foreach (var b in selected)
                {
                    var tb = b as IMyTerminalBlock;
                    if (tb == null) continue;
                    string subtype = "";
                    try { subtype = b.BlockDefinition.Id.SubtypeName ?? ""; } catch { }
                    string name = string.IsNullOrEmpty(tb.CustomName) ? subtype : tb.CustomName;
                    string code = GetBlockCode(b, idx, subtype);
                    _blockCodeMap[code] = name;
                    _blockCodeToId[code] = b.EntityId;
                    _blockNameToId[name] = b.EntityId;
                    string state = GetCompactBlockState(b, subtype);
                    sb.AppendLine($"- {code} [{state}] ({name})");
                    idx++;
                }
                if (selected.Count >= MaxBlocksInFullContext && !hasTypeFilter)
                    sb.AppendLine($"- ... ({allBlocks.Count - selected.Count} more)");
            }

            string navContext = BuildNavigationContext(grid, order);
            if (!string.IsNullOrEmpty(navContext))
                sb.Append(navContext);

            string weldContext = BuildWeldTargetsContext(grid, order);
            if (!string.IsNullOrEmpty(weldContext))
                sb.Append(weldContext);

            string dockContext = BuildDockableConnectorsContext(grid, order);
            if (!string.IsNullOrEmpty(dockContext))
                sb.Append(dockContext);

            // NEW: señales (GPS / balizas / antenas) visibles para que el LLM pueda NAVIGATE_SIGNAL
            AppendSignalsContext(sb, grid, searchTerms);

            // NEW: grids cercanas con bloques (candidatas a GRIND_STEP)
            AppendGrindTargetsContext(sb, grid, searchTerms);
            AppendTacticalThreatsContext(sb, grid);

            return sb.ToString();
        }

        // NEW: señales (GPS / balizas / antenas) visibles para que el LLM pueda usar NAVIGATE_SIGNAL
        private void AppendSignalsContext(StringBuilder sb, MyCubeGrid grid, HashSet<string> searchTerms)
        {
            var lines = new List<string>();
            var shipPos = grid.WorldMatrix.Translation;

            // 1. GPS: señales persistentes del jugador
            try
            {
                long playerId = Sandbox.ModAPI.MyAPIGateway.Session?.Player?.IdentityId ?? 0;
                var gpsList = new List<IMyGps>();
                Sandbox.ModAPI.MyAPIGateway.Session?.GPS?.GetGpsList(playerId, gpsList);
                foreach (var g in gpsList)
                {
                    if (g == null || string.IsNullOrEmpty(g.Name)) continue;
                    double d = VRageMath.Vector3D.Distance(shipPos, g.Coords);
                    if (d > 50000) continue;
                    string q = "gps|" + g.Name.ToLowerInvariant();
                    if (searchTerms.Count == 0 || searchTerms.Any(t => q.Contains(t)))
                        lines.Add($"- GPS '{g.Name}' pos=({g.Coords.X:0},{g.Coords.Y:0},{g.Coords.Z:0}) dist={d:0}m");
                }
            }
            catch { }

            // 2. Balizas y antenas de otras grillas
            foreach (var ent in MyEntities.GetEntities())
            {
                if (!(ent is MyCubeGrid other)) continue;
                if (other == grid) continue;
                double dGrid = VRageMath.Vector3D.Distance(shipPos, other.WorldMatrix.Translation);
                if (dGrid > 30000) continue;

                foreach (var b in other.GetFatBlocks<MyCubeBlock>())
                {
                    var tb = b as IMyTerminalBlock;
                    if (tb == null) continue;

                    if (b is IMyBeacon beacon && beacon.Enabled && beacon.IsWorking)
                    {
                        double d = VRageMath.Vector3D.Distance(shipPos, beacon.GetPosition());
                        lines.Add($"- Beacon '{beacon.CustomName}' pos=({beacon.GetPosition().X:0},{beacon.GetPosition().Y:0},{beacon.GetPosition().Z:0}) dist={d:0}m range={beacon.Radius:0}m");
                    }
                    else if (b is IMyRadioAntenna ant && ant.Enabled && ant.IsWorking)
                    {
                        double d = VRageMath.Vector3D.Distance(shipPos, ant.GetPosition());
                        lines.Add($"- Antenna '{ant.CustomName}' pos=({ant.GetPosition().X:0},{ant.GetPosition().Y:0},{ant.GetPosition().Z:0}) dist={d:0}m range={ant.Radius:0}m");
                    }
                }
            }

            if (lines.Count == 0) return;
            sb.AppendLine("Signals (use NAVIGATE_SIGNAL|<name>):");
            foreach (var l in lines.Take(15)) sb.AppendLine(l);
        }

        // NEW: grids cercanas con bloques (candidatas a GRIND_STEP)
        private void AppendGrindTargetsContext(StringBuilder sb, MyCubeGrid grid, HashSet<string> searchTerms)
        {
            var shipPos = grid.WorldMatrix.Translation;
            var lines = new List<string>();

            foreach (var ent in MyEntities.GetEntities())
            {
                if (!(ent is MyCubeGrid other) || other == grid) continue;

                // No sugerir grids acopladas (no son objetivo de moler)
                var mechGroup = MyCubeGridGroups.Static?.Mechanical?.GetGroup(grid);
                if (mechGroup != null && mechGroup.Nodes.Any(n => n.NodeData == other)) continue;

                double dGrid = VRageMath.Vector3D.Distance(shipPos, other.WorldMatrix.Translation);
                if (dGrid > 800) continue;

                int blockCount = 0;
                foreach (var slim in other.GetBlocks()) blockCount++;
                if (blockCount == 0) continue;

                string q = "grid|" + other.DisplayName.ToLowerInvariant();
                if (searchTerms.Count > 0 && !searchTerms.Any(t => q.Contains(t))) continue;

                lines.Add($"- Grid '{other.DisplayName}' dist={dGrid:0}m blocks={blockCount}");
                if (lines.Count >= 10) break;
            }

            if (lines.Count == 0) return;
            sb.AppendLine("GrindableGrids (use GRIND_STEP|<gridName>):");
            foreach (var l in lines) sb.AppendLine(l);
        }

        private HashSet<long> GetPbVisibleBlockIds(MyCubeGrid pbGrid)
        {
            var ids = new HashSet<long>();
            _allowedMechanicalBlockIds.Clear();
            if (pbGrid == null) return ids;

            var visitedGrids = new HashSet<long>();
            var queue = new Queue<MyCubeGrid>();

            void EnqueueGrid(MyCubeGrid g)
            {
                if (g == null || !visitedGrids.Add(g.EntityId)) return;
                queue.Enqueue(g);
            }

            EnqueueGrid(pbGrid);

            var mechGroup = MyCubeGridGroups.Static?.Mechanical?.GetGroup(pbGrid);
            if (mechGroup != null)
            {
                foreach (var node in mechGroup.Nodes)
                {
                    var subGrid = node?.NodeData;
                    if (subGrid == null) continue;
                    if (IsDockedViaConnector(pbGrid, subGrid)) continue;
                    EnqueueGrid(subGrid);
                }
            }

            while (queue.Count > 0)
            {
                var g = queue.Dequeue();
                foreach (var b in g.GetFatBlocks<MyCubeBlock>())
                {
                    ids.Add(b.EntityId);
                    _allowedMechanicalBlockIds.Add(b.EntityId);
                }
            }

            Dbg($"[context] PB-visible blocks (mechanical, no docked): {ids.Count} across {visitedGrids.Count} grids");
            return ids;
        }

        private static string GetFloatRange(MyCubeBlock b, string propId)
        {
            try
            {
                if (b is Sandbox.ModAPI.IMyTerminalBlock tb)
                {
                    var prop = tb.GetProperty(propId) as Sandbox.ModAPI.Interfaces.ITerminalProperty<float>;
                    if (prop != null)
                    {
                        float min = prop.GetMinimum(tb);
                        float max = prop.GetMaximum(tb);
                        return $"({min:0.#}..{max:0.#})";
                    }
                }
            }
            catch { }
            return "";
        }

        private static string GetBaseBlockState(MyCubeBlock b, string subtype)
        {
            if (b is IMyLightingBlock light)
            {
                var c = light.Color;
                string blink = light.BlinkIntervalSeconds > 0f ? $"|BlinkIntervalSeconds:{light.BlinkIntervalSeconds:0.#}" : "";
                string iLim = GetFloatRange(b, "Intensity");
                string rLim = GetFloatRange(b, "Radius");
                return $"Light|{(light.Enabled ? "ON" : "OFF")}|Color:{c.R / 255f:0.##},{c.G / 255f:0.##},{c.B / 255f:0.##}|Intensity:{light.Intensity:0.#}{iLim}|Radius:{light.Radius:0.#}{rLim}{blink}";
            }
            if (b is IMyThrust thrust)
                return $"Thrust|{(thrust.Enabled ? "ON" : "OFF")}|ThrustOverridePercentage:{(thrust.ThrustOverridePercentage * 100f):0}%(0..100%)";
            if (b is IMyPistonBase piston)
            {
                string vLim = GetFloatRange(b, "Velocity");
                string pLim = GetFloatRange(b, "UpperLimit");
                return $"Piston|{(piston.Enabled ? "ON" : "OFF")}|Velocity:{piston.Velocity:0.##}{vLim}|Pos:{piston.CurrentPosition:0.##}/{piston.MaxLimit:0.##}{pLim}";
            }
            if (b is IMyMotorStator rotor)
            {
                bool isHinge = subtype.IndexOf("Hinge", StringComparison.OrdinalIgnoreCase) >= 0;
                string kind = isHinge ? "Hinge" : "Rotor";
                string vLim = GetFloatRange(b, "Velocity");
                string lLim = GetFloatRange(b, "LowerLimit");
                string uLim = GetFloatRange(b, "UpperLimit");
                return $"{kind}|Angle:{rotor.Angle:0.#}|Limits:{lLim}..{uLim}|Velocity:{rotor.TargetVelocityRPM:0.#}{vLim}|RotorLock:{(rotor.RotorLock ? "1" : "0")}";
            }
            if (b is IMyDoor door)
                return $"Door|{door.Status}|Open:{(door.OpenRatio * 100f):0}%";
            if (b is IMyShipConnector conn)
                return $"Connector|{conn.Status}";
            if (b is IMyLandingGear gear)
                return $"LandingGear|{(gear.IsLocked ? "Locked" : "Unlocked")}|AutoLock:{(gear.AutoLock ? "1" : "0")}";
            if (b is IMyGasTank tank)
            {
                string gasType = subtype.IndexOf("Hydrogen", StringComparison.OrdinalIgnoreCase) >= 0 ? "H2Tank" : "O2Tank";
                double curL = tank.Capacity * tank.FilledRatio;
                return $"{gasType}|{(tank.FilledRatio * 100f):0}%({curL:0}/{tank.Capacity:0}L)|{(tank.Enabled ? "ON" : "OFF")}|Stockpile:{(tank.Stockpile ? "1" : "0")}";
            }
            if (b is IMyBatteryBlock batt)
            {
                float pct = batt.MaxStoredPower > 0f ? (batt.CurrentStoredPower / batt.MaxStoredPower) * 100f : 0f;
                return $"Battery|{pct:0}%|{batt.ChargeMode}|In:{batt.CurrentInput:0.##}|Out:{batt.CurrentOutput:0.##}MW";
            }
            if (b is IMyReactor reactor)
                return $"Reactor|{(reactor.Enabled ? "ON" : "OFF")}|Out:{reactor.CurrentOutput:0.##}/{reactor.MaxOutput:0.##}MW";
            if (b is IMySolarPanel solar)
                return $"SolarPanel|Out:{solar.CurrentOutput * 1000f:0}/{solar.MaxOutput * 1000f:0}kW";
            if (b is IMyPowerProducer powerProd)
            {
                string kind = subtype.IndexOf("Wind", StringComparison.OrdinalIgnoreCase) >= 0 ? "WindTurbine"
                            : subtype.IndexOf("Hydrogen", StringComparison.OrdinalIgnoreCase) >= 0 ? "H2Engine"
                            : "Generator";
                string st = (b is IMyFunctionalBlock fn && !fn.Enabled) ? "OFF" : "ON";
                return $"{kind}|{st}|Out:{powerProd.CurrentOutput:0.##}/{powerProd.MaxOutput:0.##}MW";
            }
            if (b is IMyRefinery refinery)
                return $"Refinery|{(!refinery.Enabled ? "OFF" : (refinery.IsProducing ? "Refining" : "Idle"))}";
            if (b is IMyAssembler assembler)
            {
                string kind = subtype.IndexOf("SurvivalKit", StringComparison.OrdinalIgnoreCase) >= 0 ? "SurvivalKit"
                            : subtype.IndexOf("Basic", StringComparison.OrdinalIgnoreCase) >= 0 ? "BasicAssembler"
                            : "Assembler";
                string status = !assembler.Enabled ? "OFF" : (assembler.IsProducing ? "Building" : "Idle");
                string mode = assembler.Mode == MyAssemblerMode.Disassembly ? "|Disassemble" : "|Assemble";
                return $"{kind}|{status}{mode}";
            }
            if (b is IMyGasGenerator gen)
                return $"O2H2Gen|{(gen.Enabled ? "ON" : "OFF")}";
            if (b is IMyAirVent vent)
                return !vent.CanPressurize
                    ? $"AirVent|Leak|{(vent.Enabled ? "ON" : "OFF")}"
                    : $"AirVent|{(vent.GetOxygenLevel() * 100f):0}%|{(vent.Depressurize ? "Depressurize" : "Pressurize")}";
            if (b is IMyCargoContainer)
                return "Cargo";
            if (b is IMyJumpDrive jump)
                return $"JumpDrive|{(jump.Enabled ? "ON" : "OFF")}|Charge:{(jump.CurrentStoredPower / Math.Max(0.01f, jump.MaxStoredPower) * 100f):0}%";
            if (b is IMyShipWelder welder)
                return $"Welder|{(welder.Enabled ? "ON" : "OFF")}";
            if (b is IMyShipGrinder grinder)
                return $"Grinder|{(grinder.Enabled ? "ON" : "OFF")}";
            if (b is IMyShipDrill drill)
                return $"Drill|{(drill.Enabled ? "ON" : "OFF")}";
            if (b is IMyLargeTurretBase turret)
                return $"Turret|{(turret.Enabled ? "ON" : "OFF")}|Range:{turret.Range:0}m";
            if (b is IMyUserControllableGun gun)
                return $"Gun|{(gun.Enabled ? "ON" : "OFF")}|Shooting:{(gun.IsShooting ? "1" : "0")}";
            if (b is IMyTimerBlock timer)
                return $"Timer|{(timer.Enabled ? "ON" : "OFF")}|Running:{(timer.IsCountingDown ? "1" : "0")}";
            if (b is IMyBeacon beacon)
                return $"Beacon|{(beacon.Enabled ? "ON" : "OFF")}|Range:{beacon.Radius:0}m";
            if (b is IMyRadioAntenna ant)
                return $"Antenna|{(ant.Enabled ? "ON" : "OFF")}|Range:{ant.Radius:0}m";
            if (b is IMyGyro gyro)
                return $"Gyro|{(gyro.Enabled ? "ON" : "OFF")}|Override:{(gyro.GyroOverride ? "1" : "0")}";
            if (b is IMyProgrammableBlock) return "ProgrammableBlock";
            if (b is IMyCockpit cockpit)
                return $"Cockpit|{(cockpit.IsUnderControl ? "CONTROLLED" : "Idle")}";
            if (b is IMyRemoteControl remote)
                return $"RemoteControl|{(remote.IsAutoPilotEnabled ? "AUTOPILOT" : "Idle")}";
            if (b is IMyProjector projector)
                return $"Projector|{(projector.Enabled ? "ON" : "OFF")}|Active:{(projector.IsWorking ? "1" : "0")}";
            if (b is IMyFunctionalBlock fblock)
                return $"Functional|{(fblock.Enabled ? "ON" : "OFF")}";
            return "Block";
        }

        private string GetCompactBlockState(MyCubeBlock b, string subtype)
        {
            // Si es un bloque con inventario, incluir info compacta de fill
            string baseState = GetBaseBlockState(b, subtype);
            try
            {
                if (b.HasInventory)
                {
                    var inv = b.GetInventory(0);
                    if (inv != null && inv.MaxVolume > 0)
                    {
                        double pct = (double)inv.CurrentVolume / (double)inv.MaxVolume * 100.0;
                        baseState += $"|Fill:{pct:0}%";
                    }
                }
            }
            catch { }
            return baseState;
        }

        private string GetBlockCode(MyCubeBlock b, int idx, string subtype)
        {
            // Código corto y único: "B1", "B2", ... o si tiene nombre custom, "N:Nombre"
            var tb = b as IMyTerminalBlock;
            if (tb != null && !string.IsNullOrEmpty(tb.CustomName))
            {
                string clean = tb.CustomName.Replace("|", " ").Replace(";", " ");
                if (clean.Length > 24) clean = clean.Substring(0, 24) + "...";
                return $"B{idx}";
            }
            return $"B{idx}";
        }

        private void AppendTacticalThreatsContext(StringBuilder sb, MyCubeGrid grid)
        {
            var shipPos = grid.WorldMatrix.Translation;
            long playerId = Sandbox.Game.World.MySession.Static?.LocalPlayerId ?? 0;
            var threats = new List<string>();

            foreach (var ent in MyEntities.GetEntities())
            {
                if (!(ent is MyCubeGrid other) || other == grid) continue;
                double d = VRageMath.Vector3D.Distance(shipPos, other.WorldMatrix.Translation);
                if (d > 2500.0) continue;

                bool isEnemy = other.GetFatBlocks<MyCubeBlock>().Any(b =>
                    b.OwnerId != 0 &&
                    b.GetUserRelationToOwner(playerId) == VRage.Game.MyRelationsBetweenPlayerAndBlock.Enemies);
                if (!isEnemy) continue;

                double spd = other.Physics?.LinearVelocity.Length() ?? 0.0;
                threats.Add($"- Hostile '{other.DisplayName}' dist={d:0}m speed={spd:0}m/s");
                if (threats.Count >= 5) break;
            }

            var myBlocks = GetConstructBlocks(grid).ToList();
            int guns = myBlocks.OfType<IMyUserControllableGun>().Count(g => g.IsFunctional);
            bool hasOffensive = myBlocks.OfType<Sandbox.ModAPI.IMyOffensiveCombatBlock>().Any(b => b.IsFunctional);
            bool hasDefensive = myBlocks.OfType<Sandbox.ModAPI.IMyDefensiveCombatBlock>().Any(b => b.IsFunctional);

            if (threats.Count > 0 || guns > 0 || hasOffensive || hasDefensive)
            {
                sb.AppendLine($"TacticalStatus: Weapons={guns}, AI_Offensive={(hasOffensive ? "Ready" : "None")}, AI_Defensive={(hasDefensive ? "Ready" : "None")}");
                if (threats.Count > 0)
                {
                    sb.AppendLine("HostileThreats (use COMBAT_MODE|attack or defend):");
                    foreach (var t in threats) sb.AppendLine(t);
                }
            }
        }
    }
}
