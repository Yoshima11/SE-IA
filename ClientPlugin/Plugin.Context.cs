using System;
using System.Collections.Concurrent;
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

        private readonly HashSet<long> _allowedMechanicalBlockIds = new();
        private readonly ConcurrentDictionary<string, string> _blockCodeMap = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, long> _blockCodeToId = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, long> _blockNameToId = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, (long entityId, string name)> _trackableEntityMap = new(StringComparer.OrdinalIgnoreCase);
        private readonly System.Collections.Concurrent.ConcurrentDictionary<long, string> _autoModeByGrid = new();
        private string _currentAutoMode
        {
            get
            {
                long gid = _currentMissionGridId != 0 ? _currentMissionGridId : _currentFlightGridId;
                return _autoModeByGrid.TryGetValue(gid, out var m) ? m : "NONE";
            }
            set
            {
                long gid = _currentMissionGridId != 0 ? _currentMissionGridId : _currentFlightGridId;
                if (string.IsNullOrEmpty(value) || value == "NONE")
                    _autoModeByGrid.Remove(gid);
                else
                    _autoModeByGrid[gid] = value;
            }
        }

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

            var sb = new StringBuilder();
            try { sb.AppendLine(BuildGridSummary(allBlocks)); }
            catch (Exception ex) { Dbg($"[context] BuildGridSummary ERROR: {ex.GetType().Name}: {ex.Message}"); sb.AppendLine("GridSummary [Error]"); }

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
                    string code = $"B{idx}";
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

            try { AppendSignalsContext(sb, grid, searchTerms); } catch (Exception ex) { Dbg($"[context] AppendSignalsContext ERROR: {ex.GetType().Name}: {ex.Message}"); }
            try { AppendGrindTargetsContext(sb, grid, searchTerms); } catch (Exception ex) { Dbg($"[context] AppendGrindTargetsContext ERROR: {ex.GetType().Name}: {ex.Message}"); }
            try { AppendTacticalThreatsContext(sb, grid); } catch (Exception ex) { Dbg($"[context] AppendTacticalThreatsContext ERROR: {ex.GetType().Name}: {ex.Message}"); }
            try { AppendTrackableEntitiesContext(sb, grid); } catch (Exception ex) { Dbg($"[context] AppendTrackableEntitiesContext ERROR: {ex.GetType().Name}: {ex.Message}"); }

            string transferContext = BuildTransferContext(grid);
            if (!string.IsNullOrEmpty(transferContext))
                sb.Append(transferContext);

            string produceContext = BuildProduceContext(grid);
            if (!string.IsNullOrEmpty(produceContext))
                sb.Append(produceContext);

            return sb.ToString();
        }

        private void AppendTrackableEntitiesContext(StringBuilder sb, MyCubeGrid grid)
        {
            _trackableEntityMap.Clear();
            var shipPos = grid.WorldMatrix.Translation;
            long playerId = Sandbox.Game.World.MySession.Static?.LocalPlayerId ?? 0;
            int idx = 1;
            var lines = new List<string>();

            var localChar = Sandbox.Game.World.MySession.Static?.LocalHumanPlayer?.Character;
            if (localChar != null)
            {
                string code = $"E{idx++}";
                string pName = Sandbox.Game.World.MySession.Static?.LocalHumanPlayer?.DisplayName ?? "Capitán";
                double d = VRageMath.Vector3D.Distance(shipPos, localChar.WorldMatrix.Translation);
                _trackableEntityMap[code] = (localChar.EntityId, pName);
                lines.Add($"- {code} [Player] '{pName}' dist={d:0}m");
            }

            foreach (var ent in MyEntities.GetEntities())
            {
                if (!(ent is MyCubeGrid other) || other == grid || other.IsStatic) continue;
                if (MyCubeGridGroups.Static?.Mechanical?.GetGroup(grid)?.Nodes.Any(n => n.NodeData == other) == true)
                    continue;

                double d = VRageMath.Vector3D.Distance(shipPos, other.WorldMatrix.Translation);
                if (d > 3000.0) continue;

                string rel = "Neutral";
                if (other.GetFatBlocks<MyCubeBlock>().Any(b => b.OwnerId != 0 && b.GetUserRelationToOwner(playerId) == VRage.Game.MyRelationsBetweenPlayerAndBlock.Enemies))
                    rel = "Enemy";
                else if (other.GetFatBlocks<MyCubeBlock>().Any(b => b.OwnerId != 0 && (b.GetUserRelationToOwner(playerId) == VRage.Game.MyRelationsBetweenPlayerAndBlock.Owner || b.GetUserRelationToOwner(playerId) == VRage.Game.MyRelationsBetweenPlayerAndBlock.Friends)))
                    rel = "Ally";

                string code = $"E{idx++}";
                double spd = other.Physics?.LinearVelocity.Length() ?? 0.0;
                _trackableEntityMap[code] = (other.EntityId, other.DisplayName);
                lines.Add($"- {code} [Ship|{rel}] '{other.DisplayName}' dist={d:0}m speed={spd:0}m/s");
                if (lines.Count >= 8) break;
            }

            if (lines.Count > 0)
            {
                sb.AppendLine("## FOLLOW (track any player or moving ship using its code E1, E2...)");
                foreach (var l in lines) sb.AppendLine(l);
            }
        }

        private string BuildTransferContext(MyCubeGrid grid)
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("## TRANSFER (choose containers based on Fill% and Items)");
                sb.AppendLine("Available inventories:");

                var connectedConn = GetConstructBlocks(grid).OfType<IMyShipConnector>()
                    .FirstOrDefault(c => c.Status == MyShipConnectorStatus.Connected);
                var dockedGrid = connectedConn?.OtherConnector?.CubeGrid as MyCubeGrid;

                // Inventarios de la nave
                foreach (var b in GetConstructBlocks(grid))
                {
                    if (!b.HasInventory) continue;
                    var tb = b as IMyTerminalBlock;
                    string name = string.IsNullOrEmpty(tb?.CustomName) ? (b.BlockDefinition.Id.SubtypeName ?? "Block") : tb.CustomName;
                    var inv = b.GetInventory(0);
                    if (inv == null || inv.MaxVolume == 0) continue;
                    double fill = (double)inv.CurrentVolume / (double)inv.MaxVolume * 100.0;
                    var items = new List<(string sub, double amt)>();
                    for (int i = 0; i < inv.ItemCount && items.Count < 5; i++)
                    {
                        var it = inv.GetItemAt(i);
                        if (it == null) continue;
                        items.Add((it.Value.Type.SubtypeId, (double)it.Value.Amount));
                    }
                    string itemsStr = items.Count > 0 ? string.Join(", ", items.Select(x => $"{x.sub}:{x.amt:0}")) : "empty";
                    sb.AppendLine($"- Ship '{name}' fill={fill:0}% items=[{itemsStr}]");
                }

                // Inventarios de la base acoplada
                if (dockedGrid != null)
                {
                    foreach (var b in GetConstructBlocks(dockedGrid))
                    {
                        if (!b.HasInventory) continue;
                        var tb = b as IMyTerminalBlock;
                        string name = string.IsNullOrEmpty(tb?.CustomName) ? (b.BlockDefinition.Id.SubtypeName ?? "Block") : tb.CustomName;
                        var inv = b.GetInventory(0);
                        if (inv == null || inv.MaxVolume == 0) continue;
                        double fill = (double)inv.CurrentVolume / (double)inv.MaxVolume * 100.0;
                        var items = new List<(string sub, double amt)>();
                        for (int i = 0; i < inv.ItemCount && items.Count < 5; i++)
                        {
                            var it = inv.GetItemAt(i);
                            if (it == null) continue;
                            items.Add((it.Value.Type.SubtypeId, (double)it.Value.Amount));
                        }
                        string itemsStr = items.Count > 0 ? string.Join(", ", items.Select(x => $"{x.sub}:{x.amt:0}")) : "empty";
                        sb.AppendLine($"- Base '{name}' fill={fill:0}% items=[{itemsStr}]");
                    }
                }
                else
                {
                    sb.AppendLine("- Base: NOT DOCKED (dock first to transfer)");
                }

                return sb.ToString();
            }
            catch { return ""; }
        }

        private string BuildProduceContext(MyCubeGrid grid)
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("## PRODUCE (choose a blueprint based on Ingredients available)");
                var allBps = GetAllAssemblerBlueprints();
                if (allBps == null || allBps.Count == 0) return "";

                // Inventario de la nave (para saber qué ingredientes tiene)
                var shipInv = GetInventoryAggregate(grid);
                int shown = 0;
                foreach (var (subtypeId, displayName, searchText) in allBps)
                {
                    if (shown >= 30) break;
                    // Buscar receta
                    var defMgr = Sandbox.Definitions.MyDefinitionManager.Static;
                    var bpDefs = defMgr?.GetBlueprintDefinitions();
                    if (bpDefs == null) break;
                    Sandbox.Definitions.MyBlueprintDefinitionBase bp = null;
                    foreach (var d in bpDefs)
                    {
                        if (d != null && d.Public && d.Id.SubtypeName == subtypeId)
                        { bp = d; break; }
                    }
                    if (bp == null || bp.Prerequisites == null || bp.Prerequisites.Length == 0) continue;

                    bool canBuild = true;
                    var needs = new List<string>();
                    foreach (var pr in bp.Prerequisites)
                    {
                        string sub = pr.Id.SubtypeName;
                        int qty = (int)pr.Amount;
                        double have = 0;
                        foreach (var kv in shipInv)
                        {
                            if (kv.Value.SubtypeId.Equals(sub, StringComparison.OrdinalIgnoreCase))
                                have += kv.Value.TotalAmount;
                        }
                        needs.Add($"{sub}:{qty}(have {have:0})");
                        if (have < qty) canBuild = false;
                    }
                    sb.AppendLine($"- {displayName} [{subtypeId}] needs: {string.Join(", ", needs)} | CanBuild: {(canBuild ? "yes" : "no")}");
                    shown++;
                }
                return sb.ToString();
            }
            catch { return ""; }
        }

        private void AppendSignalsContext(StringBuilder sb, MyCubeGrid grid, HashSet<string> searchTerms)
        {
            var lines = new List<string>();
            var shipPos = grid.WorldMatrix.Translation;
            long playerId = Sandbox.Game.World.MySession.Static?.LocalPlayerId ?? 0;

            string DescribeGravityAndAlt(VRageMath.Vector3D pos)
            {
                try
                {
                    var grav = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(pos);
                    if (grav.LengthSquared() > 0.01)
                    {
                        var planet = MyGamePruningStructure.GetClosestPlanet(pos);
                        double alt = 0;
                        if (planet != null)
                        {
                            var surf = planet.GetClosestSurfacePointGlobal(ref pos);
                            alt = VRageMath.Vector3D.Distance(pos, surf);
                        }
                        return $"Planet alt={alt:0}m";
                    }
                    return "Space";
                }
                catch { return "?"; }
            }

            string DescribeRelation(VRageMath.Vector3D pos)
            {
                try
                {
                    var sphere = new VRageMath.BoundingSphereD(pos, 5.0);
                    var ents = new List<VRage.Game.Entity.MyEntity>();
                    MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref sphere, ents);
                    foreach (var e in ents)
                    {
                        if (e is MyCubeGrid g2)
                        {
                            bool enemy = g2.GetFatBlocks<MyCubeBlock>().Any(b =>
                                b.OwnerId != 0 &&
                                b.GetUserRelationToOwner(playerId) == VRage.Game.MyRelationsBetweenPlayerAndBlock.Enemies);
                            bool ally = g2.GetFatBlocks<MyCubeBlock>().Any(b =>
                                b.OwnerId != 0 &&
                                (b.GetUserRelationToOwner(playerId) == VRage.Game.MyRelationsBetweenPlayerAndBlock.Friends ||
                                 b.GetUserRelationToOwner(playerId) == VRage.Game.MyRelationsBetweenPlayerAndBlock.Owner));
                            if (enemy) return "Enemy";
                            if (ally) return "Ally";
                            return "Neutral";
                        }
                    }
                }
                catch { }
                return "Unknown";
            }

            // 1. Rejillas aliadas/neutrales en rango visual/radar cercano (<= 15 km)
            foreach (var ent in MyEntities.GetEntities())
            {
                if (!(ent is MyCubeGrid other) || other == grid || string.IsNullOrWhiteSpace(other.DisplayName)) continue;
                if (MyCubeGridGroups.Static?.Mechanical?.GetGroup(grid)?.Nodes.Any(n => n.NodeData == other) == true)
                    continue;

                double d = VRageMath.Vector3D.Distance(shipPos, other.WorldMatrix.Translation);
                if (d > 15000.0) continue;

                string rel = DescribeRelation(other.WorldMatrix.Translation);
                if (rel == "Enemy") continue;

                string grav = DescribeGravityAndAlt(other.WorldMatrix.Translation);
                var center = other.PositionComp.WorldAABB.Center;
                lines.Add($"- Grid '{other.DisplayName}' pos=({center.X:0},{center.Y:0},{center.Z:0}) dist={d:0}m relation={rel} [{grav}]");
            }

            // 2. Marcadores GPS: disponibles a CUALQUIER distancia (sin límite de metros)
            try
            {
                var gpsList = new List<IMyGps>();
                Sandbox.ModAPI.MyAPIGateway.Session?.GPS?.GetGpsList(playerId, gpsList);
                foreach (var g in gpsList)
                {
                    if (g == null || string.IsNullOrEmpty(g.Name)) continue;
                    double d = VRageMath.Vector3D.Distance(shipPos, g.Coords);
                    string q = "gps|" + g.Name.ToLowerInvariant();
                    if (searchTerms.Count == 0 || searchTerms.Any(t => q.Contains(t)))
                    {
                        string grav = DescribeGravityAndAlt(g.Coords);
                        lines.Add($"- GPS '{g.Name}' pos=({g.Coords.X:0},{g.Coords.Y:0},{g.Coords.Z:0}) dist={d:0}m [{grav}]");
                    }
                }
            }
            catch { }

            // 3. Balizas y Antenas: SOLO si la nave está dentro de su radio real de emisión (d <= Radius)
            foreach (var ent in MyEntities.GetEntities())
            {
                if (!(ent is MyCubeGrid other) || other == grid) continue;

                foreach (var b in other.GetFatBlocks<MyCubeBlock>())
                {
                    if (b is IMyBeacon beacon && beacon.Enabled && beacon.IsWorking)
                    {
                        double d = VRageMath.Vector3D.Distance(shipPos, beacon.GetPosition());
                        if (d > beacon.Radius) continue; // Fuera de alcance de emisión

                        string rel = DescribeRelation(beacon.GetPosition());
                        string grav = DescribeGravityAndAlt(beacon.GetPosition());
                        lines.Add($"- Beacon '{beacon.CustomName}' pos=({beacon.GetPosition().X:0},{beacon.GetPosition().Y:0},{beacon.GetPosition().Z:0}) dist={d:0}m range={beacon.Radius:0}m relation={rel} [{grav}]");
                    }
                    else if (b is IMyRadioAntenna ant && ant.Enabled && ant.IsWorking)
                    {
                        double d = VRageMath.Vector3D.Distance(shipPos, ant.GetPosition());
                        if (d > ant.Radius) continue; // Fuera de alcance de emisión

                        string rel = DescribeRelation(ant.GetPosition());
                        string grav = DescribeGravityAndAlt(ant.GetPosition());
                        lines.Add($"- Antenna '{ant.CustomName}' pos=({ant.GetPosition().X:0},{ant.GetPosition().Y:0},{ant.GetPosition().Z:0}) dist={d:0}m range={ant.Radius:0}m relation={rel} [{grav}]");
                    }
                }
            }

            if (lines.Count == 0) return;
            sb.AppendLine("## NAVIGATE (choose a waypoint based on Relation, Distance, Gravity and Altitude)");
            sb.AppendLine("Prefer Ally/Neutral waypoints. Avoid Enemy waypoints. For Planet targets, use altitude >= 200m. For Space targets >= 5000m, Jump Drive is used automatically if available.");
            sb.AppendLine("Signals & Destinations:");
            foreach (var l in lines.Take(18)) sb.AppendLine(l);
        }

        private void AppendGrindTargetsContext(StringBuilder sb, MyCubeGrid grid, HashSet<string> searchTerms)
        {
            var shipPos = grid.WorldMatrix.Translation;
            var lines = new List<string>();

            foreach (var ent in MyEntities.GetEntities())
            {
                if (!(ent is MyCubeGrid other) || other == grid) continue;

                var mechGroup = MyCubeGridGroups.Static?.Mechanical?.GetGroup(grid);
                if (mechGroup != null && mechGroup.Nodes.Any(n => n.NodeData == other)) continue;

                double dGrid = VRageMath.Vector3D.Distance(shipPos, other.WorldMatrix.Translation);
                if (dGrid > 800) continue;

                int blockCount = 0;
                foreach (var slim in other.GetBlocks()) blockCount++;
                if (blockCount == 0) continue;

                string q = "grid|" + other.DisplayName.ToLowerInvariant();
                if (searchTerms.Count > 0 && !searchTerms.Any(t => q.Contains(t))) continue;

                // Relación con el jugador
                long playerId = Sandbox.Game.World.MySession.Static?.LocalPlayerId ?? 0;
                string relation = "Neutral";
                try
                {
                    bool anyEnemy = other.GetFatBlocks<MyCubeBlock>().Any(b =>
                        b.OwnerId != 0 &&
                        b.GetUserRelationToOwner(playerId) == VRage.Game.MyRelationsBetweenPlayerAndBlock.Enemies);
                    bool anyAlly = other.GetFatBlocks<MyCubeBlock>().Any(b =>
                        b.OwnerId != 0 &&
                        (b.GetUserRelationToOwner(playerId) == VRage.Game.MyRelationsBetweenPlayerAndBlock.Friends ||
                         b.GetUserRelationToOwner(playerId) == VRage.Game.MyRelationsBetweenPlayerAndBlock.Owner));
                    if (anyEnemy) relation = "Enemy";
                    else if (anyAlly) relation = "Ally";
                }
                catch { }

                // Fill del inventario de la nave (para saber si hay espacio)
                double cargoFill = 0;
                try
                {
                    double total = 0, used = 0;
                    foreach (var b in GetConstructBlocks(grid))
                    {
                        if (!b.HasInventory) continue;
                        var inv = b.GetInventory(0);
                        if (inv == null) continue;
                        total += (double)inv.MaxVolume;
                        used += (double)inv.CurrentVolume;
                    }
                    if (total > 0) cargoFill = (used / total) * 100.0;
                }
                catch { }

                lines.Add($"- Grid '{other.DisplayName}' dist={dGrid:0}m blocks={blockCount} relation={relation} shipCargoFill={cargoFill:0}%");
                if (lines.Count >= 10) break;
            }

            if (lines.Count == 0) return;
            sb.AppendLine("## GRIND (choose a grid based on Relation, CargoFill and distance)");
            sb.AppendLine("Prefer Enemy grids. Avoid Ally grids. If shipCargoFill > 85%, unload first.");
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
            string baseState = "Block";
            try { baseState = GetBaseBlockState(b, subtype); }
            catch (Exception ex) { Dbg($"[context] GetBaseBlockState ERROR: {ex.GetType().Name}: {ex.Message}"); }
            try
            {
                // Solo añadir Fill a contenedores de carga y bloques con inventario grande
                if (b is IMyCargoContainer)
                {
                    var inv = b.GetInventory(0);
                    if (inv != null && inv.MaxVolume > 0)
                    {
                        double pct = (double)inv.CurrentVolume / (double)inv.MaxVolume * 100.0;
                        baseState += $"|Fill:{pct:0}%";
                    }
                }
                else if (b.HasInventory)
                {
                    var inv = b.GetInventory(0);
                    if (inv != null && (double)inv.MaxVolume > 10.0)
                    {
                        double pct = (double)inv.CurrentVolume / (double)inv.MaxVolume * 100.0;
                        baseState += $"|Fill:{pct:0}%";
                    }
                }
            }
            catch { }
            return baseState;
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

            // Recomendación de modo basada en datos
            string recommendedMode = "None";
            if (threats.Count > 0)
            {
                if (guns > 0 && hasOffensive) recommendedMode = "Attack";
                else if (hasDefensive) recommendedMode = "Defend";
                else if (guns > 0) recommendedMode = "Defend";
                else recommendedMode = "Flee";
            }
            else
            {
                recommendedMode = "Patrol or Escort (no threats)";
            }

            if (threats.Count > 0 || guns > 0 || hasOffensive || hasDefensive)
            {
                sb.AppendLine("## AI_MODE (choose based on TacticalStatus and HostileThreats)");
                sb.AppendLine($"TacticalStatus: Weapons={guns}, AI_Offensive={(hasOffensive ? "Ready" : "None")}, AI_Defensive={(hasDefensive ? "Ready" : "None")}, HostileCount={threats.Count}");
                sb.AppendLine($"RecommendedMode: {recommendedMode}");
                sb.AppendLine("Rules: Attack only if HostileCount>0 AND Weapons>0 AND AI_Offensive=Ready. Defend if HostileCount>0 AND AI_Defensive=Ready. Patrol if no threats. Escort if following a player.");
                if (threats.Count > 0)
                {
                    sb.AppendLine("HostileThreats (use AI_MODE|attack or defend):");
                    foreach (var t in threats) sb.AppendLine(t);
                }
            }
        }
    }
}
