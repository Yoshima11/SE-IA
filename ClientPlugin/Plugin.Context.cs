using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Sandbox.Game.Entities;
using Sandbox.ModAPI.Ingame;
using SpaceEngineers.Game.ModAPI.Ingame;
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
                    if (BlockMatchesTypeFilter(b, searchTerms))
                        matched.Add((ScoreBlockForContext(b, searchTerms), b));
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
                    scored.Add((score, b));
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
            return sb.ToString();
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
            if (b is IMyOreDetector detector)
            {
                string rLim = GetFloatRange(b, "Range");
                return $"OreDetector|{(detector.Enabled ? "ON" : "OFF")}|Range:{detector.Range:0}{rLim}m";
            }
            if (b is IMyRadioAntenna antenna)
            {
                string rLim = GetFloatRange(b, "Radius");
                return $"Antenna|{(antenna.Enabled ? "ON" : "OFF")}|Radius:{antenna.Radius:0}{rLim}m";
            }
            if (b is IMyBeacon beacon)
            {
                string rLim = GetFloatRange(b, "Radius");
                return $"Beacon|{(beacon.Enabled ? "ON" : "OFF")}|Radius:{beacon.Radius:0}{rLim}m";
            }
            if (b is IMyGyro gyro)
            {
                string pLim = GetFloatRange(b, "Power");
                return $"Gyro|{(gyro.Enabled ? "ON" : "OFF")}|Power:{(gyro.GyroPower * 100f):0}%{pLim}";
            }
            if (b is IMyButtonPanel btn)
                return $"ButtonPanel|{(btn.AnyoneCanUse ? "Public" : "Restricted")}";
            if (b is IMyLargeTurretBase turret)
            {
                bool hasAmmo = turret.HasInventory && turret.GetInventory(0)?.ItemCount > 0;
                string rngLim = GetFloatRange(b, "Range");
                return $"Turret|{(turret.Enabled ? "ON" : "OFF")}|Range:{turret.Range:0}{rngLim}m|Ammo:{(hasAmmo ? "OK" : "EMPTY")}{(turret.IsShooting ? "|SHOOTING" : "")}";
            }
            if (b is IMyUserControllableGun gun)
            {
                bool hasAmmo = gun.HasInventory && gun.GetInventory(0)?.ItemCount > 0;
                return $"Weapon|{(gun.Enabled ? "ON" : "OFF")}|Ammo:{(hasAmmo ? "OK" : "EMPTY")}{(gun.IsShooting ? "|SHOOTING" : "")}";
            }
            if (b is IMyFunctionalBlock func)
            {
                string st = !b.IsFunctional ? "BROKEN" : (func.Enabled ? "ON" : "OFF");
                return $"{(string.IsNullOrEmpty(subtype) ? "Block" : subtype)}|{st}";
            }
            return string.IsNullOrEmpty(subtype) ? "Terminal" : subtype;
        }

        private static bool IsDockedViaConnector(MyCubeGrid rootGrid, MyCubeGrid candidateGrid)
        {
            if (candidateGrid == rootGrid) return false;

            foreach (var b in candidateGrid.GetFatBlocks<MyCubeBlock>())
            {
                if (b is IMyShipConnector conn && conn.Status == MyShipConnectorStatus.Connected)
                {
                    var other = conn.OtherConnector?.CubeGrid;
                    if (other != null && other != candidateGrid)
                        return true;
                }
            }
            return false;
        }

        private string BuildGridSummary(List<MyCubeBlock> allBlocks)
        {
            float batCur = 0f, batMax = 0f, powOut = 0f, powMax = 0f, powIn = 0f;
            double h2Cur = 0, h2Cap = 0, o2Cur = 0, o2Cap = 0;
            int damaged = 0;
            MyCubeGrid mainGrid = allBlocks.Count > 0 ? allBlocks[0].CubeGrid : null;

            foreach (var b in allBlocks)
            {
                if (b.SlimBlock != null && !b.SlimBlock.IsFullIntegrity) damaged++;
                if (b is IMyBatteryBlock bat)
                {
                    batCur += bat.CurrentStoredPower; batMax += bat.MaxStoredPower;
                    powOut += bat.CurrentOutput; powMax += bat.MaxOutput; powIn += bat.CurrentInput;
                }
                else if (b is IMyPowerProducer prod)
                {
                    powOut += prod.CurrentOutput; powMax += prod.MaxOutput;
                }
                else if (b is IMyGasTank tank)
                {
                    string sub = "";
                    try { sub = b.BlockDefinition.Id.SubtypeName ?? ""; } catch { }
                    if (sub.IndexOf("Hydrogen", StringComparison.OrdinalIgnoreCase) >= 0)
                    { h2Cap += tank.Capacity; h2Cur += tank.Capacity * tank.FilledRatio; }
                    else
                    { o2Cap += tank.Capacity; o2Cur += tank.Capacity * tank.FilledRatio; }
                }
            }

            var tok = new List<string>();
            if (batMax > 0f) tok.Add($"Bat:{(batCur / batMax * 100f):0}%({batCur:0.0}/{batMax:0.0}MWh)");
            if (powMax > 0f) tok.Add($"Pow:{powOut:0.00}/{powMax:0.00}MW(In:{powIn:0.00})");
            if (h2Cap > 0) tok.Add($"H2:{(h2Cur / h2Cap * 100.0):0}%");
            if (o2Cap > 0) tok.Add($"O2:{(o2Cur / o2Cap * 100.0):0}%");
            tok.Add($"Dmg:{damaged}");

            if (mainGrid != null && !mainGrid.IsStatic && mainGrid.Physics != null)
            {
                float massTons = mainGrid.Physics.Mass / 1000f;
                float speed = mainGrid.Physics.LinearVelocity.Length();
                var gravVec = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(mainGrid.WorldMatrix.Translation);
                float gravG = gravVec.Length() / 9.81f;
                tok.Add($"Mass:{massTons:0}t");
                tok.Add($"Spd:{speed:0.#}m/s");
                if (gravG > 0.02f)
                {
                    tok.Add($"Grav:{gravG:0.##}G");
                    var planet = Sandbox.Game.Entities.MyGamePruningStructure.GetClosestPlanet(mainGrid.WorldMatrix.Translation);
                    if (planet != null)
                    {
                        double surfDist = (planet.GetClosestSurfacePointGlobal(mainGrid.WorldMatrix.Translation) - mainGrid.WorldMatrix.Translation).Length();
                        tok.Add($"Alt:{surfDist:0}m");
                    }
                }
                tok.Add($"AutoMode:{_currentAutoMode}");
            }
            return $"- GridSummary [{string.Join("|", tok)}]";
        }

        private static int ScoreBlockForContext(MyCubeBlock b, HashSet<string> searchTerms)
        {
            int score = 0;
            if (b is IMyLightingBlock) score += 3;
            else if (b is IMyThrust || b is IMyGyro) score += 4;
            else if (b is IMyPistonBase || b is IMyMotorStator) score += 5;
            else if (b is IMyDoor || b is IMyShipConnector || b is IMyLandingGear) score += 5;
            else if (b is IMyBatteryBlock || b is IMyReactor || b is IMySolarPanel) score += 4;
            else if (b is IMyGasTank || b is IMyGasGenerator) score += 4;
            else if (b is IMyRefinery || b is IMyAssembler) score += 6;
            else if (b is IMyCargoContainer) score += 3;
            else if (b is IMyAirVent) score += 3;
            else if (b is IMyJumpDrive) score += 5;
            else if (b is IMyUserControllableGun) score += 4;
            else if (b is IMyShipDrill || b is IMyShipWelder || b is IMyShipGrinder) score += 4;

            if (b.SlimBlock != null && !b.SlimBlock.IsFullIntegrity) score += 10;

            if (searchTerms.Count > 0)
            {
                var tb = b as IMyTerminalBlock;
                string name = (tb?.CustomName ?? "").ToLowerInvariant();
                string sub = "";
                try { sub = b.BlockDefinition.Id.SubtypeName?.ToLowerInvariant() ?? ""; } catch { }
                foreach (var t in searchTerms)
                {
                    if (name.Contains(t) || sub.Contains(t)) score += 8;
                }
            }
            return score;
        }

        private static string GetBlockCode(MyCubeBlock b, int index, string subtype)
        {
            string prefix;
            if (b is IMyLightingBlock) prefix = "L";
            else if (b is IMyThrust) prefix = "T";
            else if (b is IMyPistonBase) prefix = "P";
            else if (b is IMyMotorStator) prefix = "R";
            else if (b is IMyDoor) prefix = "D";
            else if (b is IMyShipConnector) prefix = "C";
            else if (b is IMyLandingGear) prefix = "G";
            else if (b is IMyGasTank) prefix = "H";
            else if (b is IMyBatteryBlock) prefix = "B";
            else if (b is IMyReactor) prefix = "N";
            else if (b is IMySolarPanel) prefix = "S";
            else if (b is IMyRefinery) prefix = "F";
            else if (b is IMyAssembler) prefix = "A";
            else if (b is IMyCargoContainer) prefix = "K";
            else if (b is IMyGyro) prefix = "Y";
            else if (b is IMyAirVent) prefix = "V";
            else if (b is IMyUserControllableGun) prefix = "U";
            else if (b is IMyShipDrill) prefix = "X";
            else if (b is IMyShipWelder) prefix = "W";
            else if (b is IMyShipGrinder) prefix = "Z";
            else if (b is IMyJumpDrive) prefix = "J";
            else if (b is IMyGasGenerator) prefix = "E";
            else prefix = "O";
            return $"{prefix}{index}";
        }

        private static bool BlockMatchesTypeFilter(MyCubeBlock b, HashSet<string> searchTerms)
        {
            if (searchTerms.Contains("light") || searchTerms.Contains("luz") || searchTerms.Contains("foco")) return b is IMyLightingBlock;
            if (searchTerms.Contains("piston")) return b is IMyPistonBase;
            if (searchTerms.Contains("rotor") || searchTerms.Contains("hinge")) return b is IMyMotorStator;
            if (searchTerms.Contains("door") || searchTerms.Contains("puerta")) return b is IMyDoor;
            if (searchTerms.Contains("connector") || searchTerms.Contains("conector")) return b is IMyShipConnector;
            if (searchTerms.Contains("thrust") || searchTerms.Contains("propulsor")) return b is IMyThrust;
            if (searchTerms.Contains("gyro") || searchTerms.Contains("giroscopio")) return b is IMyGyro;
            if (searchTerms.Contains("battery") || searchTerms.Contains("bateria")) return b is IMyBatteryBlock;
            if (searchTerms.Contains("tank") || searchTerms.Contains("tanque"))
            {
                if (!(b is IMyGasTank)) return false;
                bool asksH2 = searchTerms.Contains("hydrogen") || searchTerms.Contains("hidrogeno") || searchTerms.Contains("h2");
                bool asksO2 = searchTerms.Contains("oxygen") || searchTerms.Contains("oxigeno") || searchTerms.Contains("o2");
                if (asksH2 != asksO2)
                {
                    string sub = "";
                    try { sub = b.BlockDefinition.Id.SubtypeName ?? ""; } catch { }
                    bool isH2 = sub.IndexOf("Hydrogen", StringComparison.OrdinalIgnoreCase) >= 0;
                    return asksH2 ? isH2 : !isH2;
                }
                return true;
            }
            if (searchTerms.Contains("reactor") || searchTerms.Contains("reactores")) return b is IMyReactor;
            if (searchTerms.Contains("solar")) return b is IMySolarPanel;
            if (searchTerms.Contains("turret") || searchTerms.Contains("torreta") ||
                searchTerms.Contains("arma") || searchTerms.Contains("armas") ||
                searchTerms.Contains("gatling") || searchTerms.Contains("missile") ||
                searchTerms.Contains("rocket") || searchTerms.Contains("railgun") ||
                searchTerms.Contains("artillery") || searchTerms.Contains("autocannon"))
                return b is IMyUserControllableGun;
            if (searchTerms.Contains("gear") || searchTerms.Contains("tren")) return b is IMyLandingGear;
            if (searchTerms.Contains("assembler") || searchTerms.Contains("ensamblador")) return b is IMyAssembler;
            if (searchTerms.Contains("refinery") || searchTerms.Contains("refineria")) return b is IMyRefinery;
            if (searchTerms.Contains("cargo") || searchTerms.Contains("contenedor")) return b is IMyCargoContainer;
            if (searchTerms.Contains("drill") || searchTerms.Contains("taladro")) return b is IMyShipDrill;
            if (searchTerms.Contains("welder") || searchTerms.Contains("soldador")) return b is IMyShipWelder;
            if (searchTerms.Contains("grinder") || searchTerms.Contains("amoladora")) return b is IMyShipGrinder;
            if (searchTerms.Contains("timer") || searchTerms.Contains("temporizador")) return b is IMyTimerBlock;
            if (searchTerms.Contains("vent") || searchTerms.Contains("ventilador")) return b is IMyAirVent;
            if (searchTerms.Contains("lcd") || searchTerms.Contains("pantalla")) return b is IMyTextPanel;
            if (searchTerms.Contains("antenna") || searchTerms.Contains("antena")) return b is IMyRadioAntenna;
            if (searchTerms.Contains("beacon") || searchTerms.Contains("baliza")) return b is IMyBeacon;
            if (searchTerms.Contains("generator") || searchTerms.Contains("generador")) return b is IMyGasGenerator;
            if (searchTerms.Contains("jump")) return b is IMyJumpDrive;
            if (searchTerms.Contains("cockpit") || searchTerms.Contains("seat")) return b is IMyShipController;
            if (searchTerms.Contains("locker") || searchTerms.Contains("armory")) return b.HasInventory && !(b is IMyCargoContainer);
            return true;
        }

        private static bool HasTypeFilter(HashSet<string> terms)
        {
            return terms.Contains("light") || terms.Contains("luz") || terms.Contains("foco") ||
                   terms.Contains("piston") || terms.Contains("rotor") || terms.Contains("hinge") ||
                   terms.Contains("door") || terms.Contains("puerta") ||
                   terms.Contains("connector") || terms.Contains("conector") ||
                   terms.Contains("thrust") || terms.Contains("propulsor") ||
                   terms.Contains("gyro") || terms.Contains("giroscopio") ||
                   terms.Contains("battery") || terms.Contains("bateria") ||
                   terms.Contains("tank") || terms.Contains("tanque") ||
                   terms.Contains("reactor") || terms.Contains("solar") ||
                   terms.Contains("turret") || terms.Contains("torreta") ||
                   terms.Contains("arma") || terms.Contains("armas") ||
                   terms.Contains("gear") || terms.Contains("tren") ||
                   terms.Contains("assembler") || terms.Contains("ensamblador") ||
                   terms.Contains("refinery") || terms.Contains("refineria") ||
                   terms.Contains("cargo") || terms.Contains("contenedor") ||
                   terms.Contains("drill") || terms.Contains("taladro") ||
                   terms.Contains("welder") || terms.Contains("soldador") ||
                   terms.Contains("grinder") || terms.Contains("amoladora") ||
                   terms.Contains("timer") || terms.Contains("temporizador") ||
                   terms.Contains("vent") || terms.Contains("ventilador") ||
                   terms.Contains("lcd") || terms.Contains("pantalla") ||
                   terms.Contains("antenna") || terms.Contains("antena") ||
                   terms.Contains("beacon") || terms.Contains("baliza") ||
                   terms.Contains("generator") || terms.Contains("generador") ||
                   terms.Contains("cockpit") || terms.Contains("seat") ||
                   terms.Contains("locker") || terms.Contains("armory") ||
                   terms.Contains("jump");
        }

        private static HashSet<string> ExtractSearchTerms(string order)
        {
            var terms = new HashSet<string>();
            if (string.IsNullOrWhiteSpace(order)) return terms;
            var cleaned = RemoveAccents(order.ToLowerInvariant());
            var tokens = cleaned.Split(new[] { ' ', ',', '.', '?', '¿', '!', '¡', ':', ';', '"', '\'' },
                StringSplitOptions.RemoveEmptyEntries);
            foreach (var tok in tokens)
            {
                if (tok.Length < 3 || StopWords.Contains(tok)) continue;
                terms.Add(tok);
                if (KeywordSynonyms.TryGetValue(tok, out var syns))
                    foreach (var s in syns) terms.Add(s);
            }
            return terms;
        }

        private static string RemoveAccents(string text) =>
            text.Replace('á', 'a').Replace('é', 'e').Replace('í', 'i')
                .Replace('ó', 'o').Replace('ú', 'u').Replace('ü', 'u');

        private static List<IMyBlockGroup> GetGridGroups(MyCubeGrid grid)
        {
            var groups = new List<IMyBlockGroup>();
            if (grid == null || Sandbox.ModAPI.MyAPIGateway.TerminalActionsHelper == null) return groups;
            var termSys = Sandbox.ModAPI.MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(grid);
            termSys?.GetBlockGroups(groups);
            return groups;
        }

        private static IEnumerable<MyCubeBlock> GetConstructBlocks(MyCubeGrid mainGrid)
        {
            if (mainGrid == null) yield break;
            var visitedGrids = new HashSet<long>();
            var visitedBlocks = new HashSet<long>();

            foreach (var b in YieldGridBlocks(mainGrid))
                yield return b;

            var mechGroup = MyCubeGridGroups.Static?.Mechanical?.GetGroup(mainGrid);
            if (mechGroup != null)
            {
                foreach (var node in mechGroup.Nodes)
                {
                    var subGrid = node?.NodeData;
                    if (subGrid == null || subGrid == mainGrid) continue;
                    if (IsDockedViaConnector(mainGrid, subGrid)) continue;
                    foreach (var b in YieldGridBlocks(subGrid))
                        yield return b;
                }
            }

            IEnumerable<MyCubeBlock> YieldGridBlocks(MyCubeGrid g)
            {
                if (g == null || !visitedGrids.Add(g.EntityId)) yield break;
                foreach (var b in g.GetFatBlocks<MyCubeBlock>())
                    if (visitedBlocks.Add(b.EntityId)) yield return b;
            }
        }

        private string InspectBlockSchemaAndValues(MyCubeGrid grid, string rawBlock)
        {
            var block = FindBlockByCodeOrName(grid, rawBlock);
            if (block == null) return $"Block '{rawBlock}' not found.";

            var tb = block as Sandbox.ModAPI.IMyTerminalBlock;
            if (tb == null) return $"Block '{rawBlock}' is not a terminal block.";

            string label = string.IsNullOrEmpty(tb.CustomName) ? block.BlockDefinition.Id.SubtypeName : tb.CustomName;
            var sb = new StringBuilder();
            sb.Append($"Inspect '{label}' ({block.BlockDefinition.Id.SubtypeName}): ");

            var props = new List<Sandbox.ModAPI.Interfaces.ITerminalProperty>();
            tb.GetProperties(props);
            var propStrings = new List<string>();
            foreach (var p in props)
            {
                try
                {
                    if (p.TypeName == "Boolean")
                    {
                        var bp = p as Sandbox.ModAPI.Interfaces.ITerminalProperty<bool>;
                        if (bp != null) propStrings.Add($"{p.Id}={bp.GetValue(tb)}");
                    }
                    else if (p.TypeName == "Float")
                    {
                        var fp = p as Sandbox.ModAPI.Interfaces.ITerminalProperty<float>;
                        if (fp != null)
                        {
                            float val = fp.GetValue(tb);
                            float min = fp.GetMinimum(tb);
                            float max = fp.GetMaximum(tb);
                            propStrings.Add($"{p.Id}={val:0.##}({min:0.#}..{max:0.#})");
                        }
                    }
                    else if (p.TypeName == "Color")
                    {
                        var cp = p as Sandbox.ModAPI.Interfaces.ITerminalProperty<VRageMath.Color>;
                        if (cp != null)
                        {
                            var c = cp.GetValue(tb);
                            propStrings.Add($"{p.Id}={c.R},{c.G},{c.B}");
                        }
                    }
                }
                catch { }
            }
            if (propStrings.Count > 0)
                sb.Append("Props=[" + string.Join(", ", propStrings) + "] ");

            var actions = new List<Sandbox.ModAPI.Interfaces.ITerminalAction>();
            tb.GetActions(actions);
            var actNames = actions.Select(a => a.Id).Where(id => !string.IsNullOrEmpty(id)).Take(20).ToList();
            if (actNames.Count > 0)
                sb.Append("Cmds=[" + string.Join(", ", actNames) + "]");

            return sb.ToString();
        }

        private string InspectBlockInventory(MyCubeGrid grid, string rawBlock)
        {
            var blocks = new List<MyCubeBlock>();
            if (string.IsNullOrWhiteSpace(rawBlock) || rawBlock.Equals("ALL", StringComparison.OrdinalIgnoreCase) || rawBlock == "0")
            {
                blocks.AddRange(GetConstructBlocks(grid).Where(b => b.HasInventory));
            }
            else
            {
                var single = FindBlockByCodeOrName(grid, rawBlock);
                if (single == null) return $"Block '{rawBlock}' not found.";
                if (!single.HasInventory) return $"Block '{rawBlock}' has no inventory.";
                blocks.Add(single);
            }

            var totals = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            double totalCurL = 0, totalMaxL = 0, totalMassKg = 0;
            foreach (var b in blocks)
            {
                for (int invIdx = 0; invIdx < b.InventoryCount; invIdx++)
                {
                    var inv = b.GetInventory(invIdx);
                    if (inv == null) continue;
                    totalCurL += (double)inv.CurrentVolume * 1000.0;
                    totalMaxL += (double)inv.MaxVolume * 1000.0;
                    totalMassKg += (double)inv.CurrentMass;
                    for (int i = 0; i < inv.ItemCount; i++)
                    {
                        var it = inv.GetItemAt(i);
                        if (it == null) continue;
                        string typeClean = it.Value.Type.TypeId.ToString().Replace("MyObjectBuilder_", "");
                        string key = $"{it.Value.Type.SubtypeId}({typeClean})";
                        totals[key] = totals.TryGetValue(key, out double cur) ? cur + (double)it.Value.Amount : (double)it.Value.Amount;
                    }
                }
            }

            if (totals.Count == 0)
                return $"Inventory ({rawBlock}): empty.";

            var top = totals.OrderByDescending(kv => kv.Value)
                            .Take(25)
                            .Select(kv => $"{kv.Key}:{kv.Value:0.##}");
            string metrics = totalMaxL > 0 ? $" [Vol:{totalCurL:0}/{totalMaxL:0}L|Mass:{totalMassKg:0}kg]" : "";
            return $"Inventory ({rawBlock}){metrics}: {string.Join(", ", top)}";
        }

        private static string FormatInventoryMetrics(MyCubeBlock b)
        {
            if (b == null || !b.HasInventory || b.InventoryCount <= 0) return "";

            if (b.InventoryCount == 1)
            {
                var inv = b.GetInventory(0);
                if (inv == null) return "";
                float maxL = (float)inv.MaxVolume * 1000f;
                if (maxL <= 0f) return "";
                float curL = (float)inv.CurrentVolume * 1000f;
                float massKg = (float)inv.CurrentMass;
                float pct = (curL / maxL) * 100f;
                return $"|Inv:{pct:0}%({curL:0}/{maxL:0}L,{massKg:0}kg)";
            }

            // Bloques con 2 inventarios (Refinerías, Ensambladores, Survival Kit): In (0) y Out (1)
            var invIn = b.GetInventory(0);
            var invOut = b.GetInventory(1);
            var parts = new List<string>();
            float totalMass = 0f;

            if (invIn != null && (float)invIn.MaxVolume > 0f)
            {
                float curIn = (float)invIn.CurrentVolume * 1000f;
                float maxIn = (float)invIn.MaxVolume * 1000f;
                totalMass += (float)invIn.CurrentMass;
                parts.Add($"In:{curIn:0}/{maxIn:0}L");
            }
            if (invOut != null && (float)invOut.MaxVolume > 0f)
            {
                float curOut = (float)invOut.CurrentVolume * 1000f;
                float maxOut = (float)invOut.MaxVolume * 1000f;
                totalMass += (float)invOut.CurrentMass;
                parts.Add($"Out:{curOut:0}/{maxOut:0}L");
            }

            if (parts.Count == 0) return "";
            return $"|Inv({string.Join(",", parts)},{totalMass:0}kg)";
        }

        private static string GetCompactBlockState(MyCubeBlock b, string subtype)
        {
            string state = GetBaseBlockState(b, subtype);
            state += FormatInventoryMetrics(b);

            if (b.SlimBlock != null && !b.SlimBlock.IsFullIntegrity)
            {
                float hp = (b.SlimBlock.Integrity / b.SlimBlock.MaxIntegrity) * 100f;
                state += $"|{(b.IsFunctional ? "DMG" : "BROKEN")}:{hp:0}%";
            }
            return state;
        }

        private string BuildTacticalTelemetry(MyCubeGrid grid)
        {
            if (grid == null) return "";

            var sb = new StringBuilder();
            sb.AppendLine($"Nave/Base: '{grid.DisplayName}'");

            // 1. Energía y autonomía
            float batCur = 0f, batMax = 0f, batIn = 0f, batOut = 0f;
            float genOut = 0f, genMax = 0f;
            double h2Cur = 0, h2Cap = 0, o2Cur = 0, o2Cap = 0;
            int damaged = 0, emptyTurrets = 0, totalTurrets = 0;
            var queueItems = new List<string>();
            int activeRefineries = 0, totalRefineries = 0;

            foreach (var b in GetConstructBlocks(grid))
            {
                if (b.SlimBlock != null && !b.SlimBlock.IsFullIntegrity) damaged++;

                if (b is IMyBatteryBlock bat)
                {
                    batCur += bat.CurrentStoredPower;
                    batMax += bat.MaxStoredPower;
                    batIn += bat.CurrentInput;
                    batOut += bat.CurrentOutput;
                }
                else if (b is IMyPowerProducer prod)
                {
                    genOut += prod.CurrentOutput;
                    genMax += prod.MaxOutput;
                }
                else if (b is IMyGasTank tank)
                {
                    string sub = "";
                    try { sub = b.BlockDefinition.Id.SubtypeName ?? ""; } catch { }
                    if (sub.IndexOf("Hydrogen", StringComparison.OrdinalIgnoreCase) >= 0)
                    { h2Cap += tank.Capacity; h2Cur += tank.Capacity * tank.FilledRatio; }
                    else
                    { o2Cap += tank.Capacity; o2Cur += tank.Capacity * tank.FilledRatio; }
                }
                else if (b is IMyRefinery refi)
                {
                    totalRefineries++;
                    if (refi.Enabled && refi.IsProducing) activeRefineries++;
                }
                else if (b is IMyAssembler asm && asm.Enabled && !asm.IsQueueEmpty)
                {
                    var q = new List<Sandbox.ModAPI.Ingame.MyProductionItem>();
                    asm.GetQueue(q);
                    foreach (var qi in q.Take(4))
                        queueItems.Add($"{qi.BlueprintId.SubtypeName} x{(double)qi.Amount:0}");
                }
                else if (b is IMyLargeTurretBase turret)
                {
                    totalTurrets++;
                    bool hasAmmo = turret.HasInventory && turret.GetInventory(0)?.ItemCount > 0;
                    if (!hasAmmo) emptyTurrets++;
                }
            }

            if (batMax > 0f || genMax > 0f)
            {
                float netMw = batIn - batOut;
                string autonomy = "";
                if (batMax > 0f)
                {
                    if (netMw < -0.01f)
                    {
                        double hours = batCur / Math.Abs(netMw);
                        autonomy = hours >= 1.0 ? $" | Autonomía baterías: ~{hours:0.1} h" : $" | Autonomía baterías: ~{(hours * 60.0):0} min";
                    }
                    else if (netMw > 0.01f && batCur < batMax)
                    {
                        double hours = (batMax - batCur) / netMw;
                        autonomy = $" | Carga completa en: ~{hours:0.1} h";
                    }
                    else
                    {
                        autonomy = " | Balance energético estable";
                    }
                }
                sb.AppendLine($"Energía: Baterías {(batMax > 0 ? (batCur / batMax * 100f) : 0):0}% ({batCur:0.0}/{batMax:0.0} MWh) | Generación {genOut:0.0}/{genMax:0.0} MW | Balance neto baterías {netMw:+0.00;-0.00;0.00} MW{autonomy}");
            }

            // 1b. Masa, empuje vertical y margen de carga útil en gravedad
            if (!grid.IsStatic && grid.Physics != null)
            {
                double massKg = grid.Physics.Mass;
                var gravVec = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(grid.WorldMatrix.Translation);
                double gravMag = gravVec.Length();

                if (gravMag > 0.1)
                {
                    var upDir = -VRageMath.Vector3D.Normalize(gravVec);
                    double maxUpThrustN = 0.0;
                    foreach (var b in GetConstructBlocks(grid))
                    {
                        if (b is IMyThrust t && t.Enabled && t.IsFunctional)
                        {
                            double align = VRageMath.Vector3D.Dot(t.WorldMatrix.Backward, upDir);
                            if (align > 0.2)
                                maxUpThrustN += t.MaxEffectiveThrust * align;
                        }
                    }

                    if (maxUpThrustN > 1.0)
                    {
                        double maxLiftMassKg = maxUpThrustN / gravMag;
                        double remainingPayloadTons = (maxLiftMassKg - massKg) / 1000.0;
                        double thrustLoadPct = (massKg / maxLiftMassKg) * 100.0;

                        if (remainingPayloadTons >= 0)
                            sb.AppendLine($"Sustentación: Masa actual {(massKg / 1000.0):0.1} t | Carga útil restante: +{remainingPayloadTons:0.1} t (uso empuje vertical {thrustLoadPct:0}%)");
                        else
                            sb.AppendLine($"Sustentación: Masa actual {(massKg / 1000.0):0.1} t | SOBRECARGA: +{Math.Abs(remainingPayloadTons):0.1} t sobre el límite de despegue ({thrustLoadPct:0}%)");
                    }
                }
                else
                {
                    sb.AppendLine($"Masa actual en espacio: {(massKg / 1000.0):0.1} t");
                }
            }

            if (h2Cap > 0 || o2Cap > 0)
            {
                var gasParts = new List<string>();
                if (h2Cap > 0) gasParts.Add($"H2 {(h2Cur / h2Cap * 100.0):0}% ({h2Cur:0}/{h2Cap:0} L)");
                if (o2Cap > 0) gasParts.Add($"O2 {(o2Cur / o2Cap * 100.0):0}% ({o2Cur:0}/{o2Cap:0} L)");
                sb.AppendLine("Gases: " + string.Join(" | ", gasParts));
            }

            if (totalRefineries > 0 || queueItems.Count > 0)
            {
                string qStr = queueItems.Count > 0 ? string.Join(", ", queueItems.Take(6)) : "cola vacía";
                sb.AppendLine($"Producción: Refinerías activas {activeRefineries}/{totalRefineries} | Ensambladores: {qStr}");
            }

            if (totalTurrets > 0 || damaged > 0)
            {
                sb.AppendLine($"Defensa/Integridad: {damaged} bloques dañados | Torretas {totalTurrets - emptyTurrets}/{totalTurrets} con munición");
            }

            // 2. Inventario clasificado (Lingotes, Minerales, Componentes)
            var agg = GetInventoryAggregate(grid);
            if (agg.Count > 0)
            {
                var ingots = new List<string>();
                var ores = new List<string>();
                var comps = new List<string>();

                foreach (var kv in agg.Values.OrderByDescending(x => x.TotalAmount))
                {
                    string entry = $"{kv.SubtypeId}:{FormatAmount(kv.TotalAmount)}";
                    if (kv.TypeId.Contains("Ingot") && ingots.Count < 10) ingots.Add(entry);
                    else if (kv.TypeId.Contains("Ore") && ores.Count < 8) ores.Add(entry);
                    else if (kv.TypeId.Contains("Component") && comps.Count < 12) comps.Add(entry);
                }

                if (ingots.Count > 0) sb.AppendLine("Lingotes: " + string.Join(", ", ingots));
                if (ores.Count > 0)   sb.AppendLine("Minerales: " + string.Join(", ", ores));
                if (comps.Count > 0)  sb.AppendLine("Componentes: " + string.Join(", ", comps));
            }

            return sb.ToString().TrimEnd();
        }

        private static string BuildNavigationContext(MyCubeGrid grid, string order)
        {
            if (string.IsNullOrWhiteSpace(order)) return "";
            string lower = RemoveAccents(order.ToLowerInvariant());
            bool asksNav = lower.Contains("gps:") || lower.Contains("navega") || lower.Contains("vuela") ||
                           lower.Contains("dirigete") || lower.Contains("rumbo") || lower.Contains("piloto") ||
                           lower.Contains("marcador") || lower.Contains("baliza") || lower.Contains("antena") ||
                           lower.Contains("coordenada") || lower.Contains("llevame") || lower.Contains("hasta ") ||
                           lower.Contains("ir a ") || lower.Contains("ve a ") || lower.Contains("ve hacia") ||
                           lower.Contains("acercate") || lower.Contains("senal");
            if (!asksNav) return "";

            var sb = new StringBuilder();
            var playerPos = grid != null ? grid.WorldMatrix.Translation : VRageMath.Vector3D.Zero;
            var waypoints = new List<(double dist, string line)>();

            // 1. Marcadores GPS del jugador
            try
            {
                long playerId = Sandbox.Game.World.MySession.Static?.LocalPlayerId ?? 0;
                if (playerId != 0 && Sandbox.ModAPI.MyAPIGateway.Session?.GPS != null)
                {
                    var gpsList = Sandbox.ModAPI.MyAPIGateway.Session.GPS.GetGpsList(playerId);
                    if (gpsList != null)
                    {
                        foreach (var g in gpsList)
                        {
                            if (g == null) continue;
                            double d = VRageMath.Vector3D.Distance(playerPos, g.Coords);
                            waypoints.Add((d, $"- GPS \"{g.Name}\" -> X:{g.Coords.X:0.##}, Y:{g.Coords.Y:0.##}, Z:{g.Coords.Z:0.##} ({d:0}m)"));
                        }
                    }
                }
            }
            catch { }

            // 2. Balizas y Antenas activas en el mundo
            try
            {
                long localPlayerId = Sandbox.Game.World.MySession.Static?.LocalPlayerId ?? 0;
                foreach (var ent in MyEntities.GetEntities())
                {
                    if (ent is MyCubeGrid otherGrid && otherGrid != grid)
                    {
                        foreach (var b in otherGrid.GetFatBlocks<MyCubeBlock>())
                        {
                            if (b is IMyBeacon beacon && beacon.IsFunctional)
                            {
                                double d = VRageMath.Vector3D.Distance(playerPos, beacon.WorldMatrix.Translation);
                                double maxRange = beacon.Radius > 1f ? Math.Max(beacon.Radius, 10000.0) : 50000.0;
                                if (d <= maxRange)
                                {
                                    string bName = string.IsNullOrEmpty(beacon.CustomName) ? otherGrid.DisplayName : beacon.CustomName;
                                    string rel = GetRelationTag(b.GetUserRelationToOwner(localPlayerId));
                                    var pos = beacon.WorldMatrix.Translation;
                                    waypoints.Add((d, $"- Beacon [{rel}] \"{bName}\" ({otherGrid.DisplayName}) -> X:{pos.X:0.##}, Y:{pos.Y:0.##}, Z:{pos.Z:0.##} ({d:0}m)"));
                                }
                            }
                            else if (b is IMyRadioAntenna antenna && antenna.IsFunctional)
                            {
                                double d = VRageMath.Vector3D.Distance(playerPos, antenna.WorldMatrix.Translation);
                                double maxRange = antenna.Radius > 1f ? Math.Max(antenna.Radius, 10000.0) : 50000.0;
                                if (d <= maxRange)
                                {
                                    string aName = string.IsNullOrEmpty(antenna.CustomName) ? otherGrid.DisplayName : antenna.CustomName;
                                    string rel = GetRelationTag(b.GetUserRelationToOwner(localPlayerId));
                                    var pos = antenna.WorldMatrix.Translation;
                                    waypoints.Add((d, $"- Antenna [{rel}] \"{aName}\" ({otherGrid.DisplayName}) -> X:{pos.X:0.##}, Y:{pos.Y:0.##}, Z:{pos.Z:0.##} ({d:0}m)"));
                                }
                            }
                        }
                    }
                }
            }
            catch { }

            if (waypoints.Count == 0) return "";

            sb.AppendLine("Navigation Waypoints (GPS, Beacons & Antennas):");
            foreach (var w in waypoints.OrderBy(x => x.dist).Take(25))
                sb.AppendLine(w.line);

            return sb.ToString();
        }

        private static string GetRelationTag(VRage.Game.MyRelationsBetweenPlayerAndBlock rel)
        {
            switch (rel)
            {
                case VRage.Game.MyRelationsBetweenPlayerAndBlock.Owner:
                case VRage.Game.MyRelationsBetweenPlayerAndBlock.FactionShare:
                    return "Aliada";
                case VRage.Game.MyRelationsBetweenPlayerAndBlock.Enemies:
                    return "Hostil";
                default:
                    return "Neutral";
            }
        }

        private static VRageMath.Vector3D GetSafeApproachCoords(VRageMath.Vector3D origin, VRageMath.Vector3D target, double standoffMeters = 150.0)
        {
            var dir = target - origin;
            double dist = dir.Length();
            if (dist <= standoffMeters) return origin;
            return target - (dir / dist) * standoffMeters;
        }
    }
}
