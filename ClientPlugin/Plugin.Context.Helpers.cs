using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Sandbox.Game.Entities;
using Sandbox.ModAPI.Ingame;
using Sandbox.ModAPI.Interfaces;
using SpaceEngineers.Game.ModAPI.Ingame;
using VRage.Game.ModAPI;
using VRage.Game.ModAPI.Ingame;

namespace ClientPlugin
{
    public partial class Plugin
    {
        // ============================================================
        // Helpers de contexto (los que faltaban)
        // ============================================================

        // Devuelve todos los bloques de la grilla mecánica (incluye subgrids unidos por rotores/pistones,
        // excluye grillas acopladas por conector).
        private static IEnumerable<MyCubeBlock> GetConstructBlocks(MyCubeGrid grid)
        {
            if (grid == null) yield break;

            var visited = new HashSet<long>();
            var queue = new Queue<MyCubeGrid>();
            queue.Enqueue(grid);
            visited.Add(grid.EntityId);

            var mechGroup = MyCubeGridGroups.Static?.Mechanical?.GetGroup(grid);
            if (mechGroup != null)
            {
                foreach (var node in mechGroup.Nodes)
                {
                    var sub = node?.NodeData;
                    if (sub == null) continue;
                    if (IsDockedViaConnector(grid, sub)) continue;
                    if (visited.Add(sub.EntityId))
                        queue.Enqueue(sub);
                }
            }

            while (queue.Count > 0)
            {
                var g = queue.Dequeue();
                foreach (var b in g.GetFatBlocks<MyCubeBlock>())
                    yield return b;
            }
        }

        // Devuelve los grupos de bloques de la grilla (o de su constructo mecánico)
        private List<IMyBlockGroup> GetGridGroups(MyCubeGrid grid)
        {
            var result = new List<IMyBlockGroup>();
            if (grid == null) return result;

            try
            {
                var all = new List<IMyBlockGroup>();
                var gts = Sandbox.ModAPI.MyAPIGateway.TerminalActionsHelper?.GetTerminalSystemForGrid(grid);
                if (gts == null) return result;
                gts.GetBlockGroups(all);

                var blockIds = new HashSet<long>(GetConstructBlocks(grid).Select(b => b.EntityId));
                if (blockIds.Count == 0) return result;

                var tmp = new List<IMyTerminalBlock>();
                foreach (var grp in all)
                {
                    if (grp == null) continue;
                    tmp.Clear();
                    grp.GetBlocks(tmp);
                    if (tmp.Any(tb => blockIds.Contains(tb.EntityId)))
                        result.Add(grp);
                }
            }
            catch { }

            return result;
        }

        // Devuelve true si las dos grillas están unidas por un conector (no por rotor/pistón)
        private static bool IsDockedViaConnector(MyCubeGrid a, MyCubeGrid b)
        {
            if (a == null || b == null || a == b) return false;
            try
            {
                foreach (var block in a.GetFatBlocks<MyCubeBlock>())
                {
                    if (block is IMyShipConnector conn && conn.Status == MyShipConnectorStatus.Connected)
                    {
                        var other = conn.OtherConnector?.CubeGrid;
                        if (other != null && other.EntityId == b.EntityId)
                            return true;
                    }
                }
            }
            catch { }
            return false;
        }

        // Quita acentos (para normalizar búsquedas / comparaciones)
        private static string RemoveAccents(string s)
        {
            if (string.IsNullOrEmpty(s)) return s ?? "";
            var normalized = s.Normalize(System.Text.NormalizationForm.FormD);
            var sb = new StringBuilder(normalized.Length);
            foreach (var c in normalized)
            {
                var cat = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c);
                if (cat != System.Globalization.UnicodeCategory.NonSpacingMark)
                    sb.Append(c);
            }
            return sb.ToString().Normalize(System.Text.NormalizationForm.FormC);
        }

        // Extrae términos de búsqueda de una orden del jugador
        private HashSet<string> ExtractSearchTerms(string order)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(order)) return result;

            var lower = RemoveAccents(order.ToLowerInvariant());
            var tokens = lower.Split(new[] { ' ', ',', '.', '?', '¿', '!', '¡', ':', ';', '"', '\'', '\n', '\t' },
                StringSplitOptions.RemoveEmptyEntries);

            var stopWords = new HashSet<string>
            {
                "cuanto", "cuanta", "cuantos", "cuantas", "hay", "queda", "quedan",
                "tenemos", "tiene", "tienen", "que", "cual", "en", "el", "la", "los",
                "las", "un", "una", "de", "del", "y", "o", "a", "por", "para", "con",
                "sin", "mi", "mis", "tu", "tus", "su", "sus", "nuestra", "nuestro",
                "inventario", "contenedor", "cargo", "bodega", "almacen", "nave", "base",
                "por favor", "favor", "sí", "si", "no", "me", "te", "se", "le", "les",
                "lo", "al", "ya", "es", "son", "fue", "era", "está", "esta", "estan"
            };

            foreach (var tok in tokens)
            {
                if (tok.Length < 2) continue;
                if (stopWords.Contains(tok)) continue;
                result.Add(tok);
            }
            return result;
        }

        // ¿Hay algún filtro de tipo (bloque, grupo, tag) en los términos?
        private bool HasTypeFilter(HashSet<string> searchTerms)
        {
            if (searchTerms == null || searchTerms.Count == 0) return false;

            // Palabras clave que indican "hay filtro real" (no una pregunta genérica)
            var filterWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "grupo", "grupos", "luz", "luces", "puerta", "puertas", "porton", "portones",
                "bateria", "baterias", "reactor", "reactores", "motor", "motores",
                "propulsor", "propulsores", "tanque", "tanques", "gyro", "giroscopio", "giroscopios",
                "soldador", "soldadores", "amoladora", "amoladoras", "taladro", "taladros",
                "conector", "conectores", "piston", "pistones", "rotor", "rotores",
                "torreta", "torretas", "arma", "armas", "tren", "trenes",
                "generador", "generadores", "ensamblador", "ensambladores",
                "refineria", "refinerias", "pantalla", "pantallas", "antena", "antenas",
                "baliza", "balizas", "temporizador", "temporizadores", "sensor", "sensores",
                "camara", "camaras", "luces", "lcd", "textpanel", "bateria"
            };

            return searchTerms.Any(t => filterWords.Contains(t));
        }

        // Score de un bloque para ordenarlo en el contexto (más alto = más relevante)
        private int ScoreBlockForContext(MyCubeBlock b, HashSet<string> searchTerms)
        {
            if (b == null) return 0;
            int score = 50; // base

            var tb = b as IMyTerminalBlock;
            if (tb == null) return score;

            string name = (tb.CustomName ?? "").ToLowerInvariant();
            string subtype = "";
            try { subtype = (b.BlockDefinition.Id.SubtypeName ?? "").ToLowerInvariant(); } catch { }

            // Bonus por bloques "interesantes"
            if (b is IMyShipConnector) score += 30;
            if (b is IMyLandingGear) score += 30;
            if (b is IMyCockpit) score += 25;
            if (b is IMyRemoteControl) score += 25;
            if (b is IMyProgrammableBlock) score += 20;

            // Bonus por coincidencia con términos de búsqueda
            if (searchTerms != null)
            {
                foreach (var term in searchTerms)
                {
                    if (name.Contains(term)) score += 40;
                    if (subtype.Contains(term)) score += 20;
                }
            }

            // Bonus si está dañado o incompleto
            if (b.SlimBlock != null && !b.SlimBlock.IsFullIntegrity) score += 15;

            return score;
        }

        // ¿El bloque coincide con algún filtro de búsqueda?
        private bool BlockMatchesTypeFilter(MyCubeBlock b, HashSet<string> searchTerms)
        {
            if (b == null || searchTerms == null || searchTerms.Count == 0) return true;

            var tb = b as IMyTerminalBlock;
            if (tb == null) return false;

            string name = (tb.CustomName ?? "").ToLowerInvariant();
            string subtype = "";
            try { subtype = (b.BlockDefinition.Id.SubtypeName ?? "").ToLowerInvariant(); } catch { }

            foreach (var term in searchTerms)
            {
                if (name.Contains(term) || subtype.Contains(term)) return true;
            }

            // Comprobar sinónimos
            foreach (var kv in KeywordSynonyms)
            {
                if (name.Contains(kv.Key) || subtype.Contains(kv.Key))
                {
                    if (kv.Value.Any(syn => searchTerms.Any(t => t.Contains(syn) || syn.Contains(t))))
                        return true;
                }
                if (kv.Value.Any(syn => searchTerms.Contains(syn)) &&
                    (name.Contains(kv.Key) || subtype.Contains(kv.Key)))
                    return true;
            }

            return false;
        }

        // Resumen compacto de la grilla (Bat, Pow, H2, O2, Dmg, Mass, Spd, Grav, Lift, Alt, AutoMode)
        private string BuildGridSummary(List<MyCubeBlock> allBlocks)
        {
            if (allBlocks == null || allBlocks.Count == 0)
                return "GridSummary [Empty]";

            float batCur = 0f, batMax = 0f, powOut = 0f, powMax = 0f;
            double h2Cur = 0, h2Cap = 0, o2Cur = 0, o2Cap = 0;
            int damaged = 0;
            float thrustUpN = 0f;

            foreach (var b in allBlocks)
            {
                if (b == null) continue;
                if (b.SlimBlock != null && !b.SlimBlock.IsFullIntegrity) damaged++;

                if (b is IMyBatteryBlock bat)
                {
                    batCur += bat.CurrentStoredPower;
                    batMax += bat.MaxStoredPower;
                    powOut += bat.CurrentOutput;
                    powMax += bat.MaxOutput;
                }
                else if (b is IMyPowerProducer prod)
                {
                    powOut += prod.CurrentOutput;
                    powMax += prod.MaxOutput;
                }
                else if (b is IMyGasTank tank)
                {
                    string sub = "";
                    try { sub = b.BlockDefinition.Id.SubtypeName ?? ""; } catch { }
                    if (sub.IndexOf("Hydrogen", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        h2Cap += tank.Capacity;
                        h2Cur += tank.Capacity * tank.FilledRatio;
                    }
                    else
                    {
                        o2Cap += tank.Capacity;
                        o2Cur += tank.Capacity * tank.FilledRatio;
                    }
                }
                else if (b is IMyThrust thrust && thrust.IsFunctional)
                {
                    thrustUpN += thrust.MaxEffectiveThrust;
                }
            }

            // Posición / gravedad / altitud / masa
            var firstBlock = allBlocks[0];
            var pos = firstBlock.CubeGrid?.WorldMatrix.Translation ?? VRageMath.Vector3D.Zero;
            var grav = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(pos);
            double gravMag = grav.Length();
            double massKg = firstBlock.CubeGrid?.Physics?.Mass ?? 0.0;
            double massT = massKg / 1000.0;

            double alt = 0;
            if (gravMag > 0.01)
            {
                var controller = allBlocks.OfType<IMyShipController>().FirstOrDefault(c => c.CanControlShip);
                if (controller != null)
                    controller.TryGetPlanetElevation(MyPlanetElevation.Surface, out alt);
            }

            // Velocidad
            double spd = 0;
            var shipCtrl = allBlocks.OfType<IMyShipController>().FirstOrDefault();
            if (shipCtrl != null)
                spd = shipCtrl.GetShipVelocities().LinearVelocity.Length();

            var parts = new List<string>();
            bool hasShipCtrl = allBlocks.OfType<IMyShipController>().Any(c => c.CanControlShip && c.IsFunctional);
            bool isStatic = firstBlock.CubeGrid?.IsStatic ?? false;
            if (isStatic) parts.Add("StaticStation");
            if (!hasShipCtrl) parts.Add("NoCockpit");
            if (batMax > 0f) parts.Add($"Bat:{(batCur / batMax * 100f):0}%");
            if (powMax > 0f) parts.Add($"Pow:{powOut:0.0}/{powMax:0.0}MW");
            if (h2Cap > 0) parts.Add($"H2:{(h2Cur / h2Cap * 100.0):0}%");
            if (o2Cap > 0) parts.Add($"O2:{(o2Cur / o2Cap * 100.0):0}%");
            parts.Add($"Dmg:{damaged}");
            parts.Add($"Mass:{massT:0}t");
            parts.Add($"Spd:{spd:0}m/s");
            parts.Add($"Grav:{(gravMag > 0.01 ? (gravMag / 9.81).ToString("0.0") + "G" : "0G")}");
            if (gravMag > 0.01)
            {
                double liftMaxT = gravMag > 0.01 ? (thrustUpN / gravMag) / 1000.0 : 0;
                parts.Add($"Lift:{massT:0}/{liftMaxT:0}t");
                parts.Add($"Alt:{alt:0}m");
            }
            parts.Add($"AutoMode:{_currentAutoMode}");

            return $"GridSummary [{string.Join("|", parts)}]";
        }

        // Contexto de waypoints de navegación (GPS / balizas / antenas / grillas)
        private string BuildNavigationContext(MyCubeGrid grid, string order)
        {
            if (grid == null) return "";
            try
            {
                var waypoints = GetActiveNavigationWaypoints(grid);
                if (waypoints == null || waypoints.Count == 0) return "";

                var sb = new StringBuilder();
                sb.AppendLine("Navigation Waypoints (copy x/y/z into NAVIGATE):");
                foreach (var w in waypoints.Take(20))
                {
                    string typeLabel = string.IsNullOrEmpty(w.Type) ? "WP" : w.Type;
                    sb.AppendLine($"- {typeLabel} '{w.Name}' on '{w.GridName}' pos=({w.Coords.X:0},{w.Coords.Y:0},{w.Coords.Z:0})");
                }
                return sb.ToString();
            }
            catch { return ""; }
        }

        // Contexto de objetivos de soldadura (bloques incompletos o proyectados)
        private string BuildWeldTargetsContext(MyCubeGrid grid, string order)
        {
            if (grid == null || _weldTargetMap == null) return "";
            try
            {
                _weldTargetMap.Clear();
                var shipPos = grid.WorldMatrix.Translation;
                int idx = 1;

                foreach (var ent in MyEntities.GetEntities())
                {
                    if (!(ent is MyCubeGrid other) || other == grid) continue;
                    if (MyCubeGridGroups.Static?.Mechanical?.GetGroup(grid)?.Nodes.Any(n => n.NodeData == other) == true)
                        continue;

                    double dGrid = VRageMath.Vector3D.Distance(shipPos, other.WorldMatrix.Translation);
                    if (dGrid > 1500.0) continue;

                    foreach (VRage.Game.ModAPI.IMySlimBlock slim in other.GetBlocks())
                    {
                        if (slim.IsFullIntegrity) continue;
                        var missing = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                        slim.GetMissingComponents(missing);

                        string code = $"W{idx++}";
                        string label = slim.FatBlock is IMyTerminalBlock tb && !string.IsNullOrEmpty(tb.CustomName)
                            ? tb.CustomName
                            : slim.BlockDefinition.Id.SubtypeName;
                        double dist = VRageMath.Vector3D.Distance(shipPos, other.GridIntegerToWorld(slim.Position));

                        _weldTargetMap[code] = new WeldTargetInfo
                        {
                            Code = code,
                            BlockLabel = label,
                            GridName = other.DisplayName,
                            GridId = other.EntityId,
                            Distance = dist,
                            Integrity = slim.Integrity / Math.Max(1f, slim.MaxIntegrity),
                            Missing = missing,
                            GridPos = slim.Position
                        };
                        if (_weldTargetMap.Count >= 15) break;
                    }
                    if (_weldTargetMap.Count >= 15) break;
                }

                if (_weldTargetMap.Count == 0) return "";
                var sb = new StringBuilder();
                sb.AppendLine("Weldable Targets (use code W1, W2... for a specific block, or Grid name for the whole structure):");
                foreach (var kv in _weldTargetMap)
                {
                    var wt = kv.Value;
                    string needs = wt.Missing != null && wt.Missing.Count > 0
                        ? string.Join(", ", wt.Missing.Select(m => $"{m.Key}:{m.Value}"))
                        : "none";
                    sb.AppendLine($"- {wt.Code} [{wt.BlockLabel}|{wt.Integrity * 100f:0}%] on Grid \"{wt.GridName}\" ({wt.Distance:0}m) -> Needs: {needs}");
                }
                return sb.ToString();
            }
            catch { return ""; }
        }

        // Contexto de conectores acoplables cercanos
        private string BuildDockableConnectorsContext(MyCubeGrid grid, string order)
        {
            if (grid == null) return "";
            try
            {
                var lines = new List<string>();
                var shipPos = grid.WorldMatrix.Translation;
                long playerId = Sandbox.Game.World.MySession.Static?.LocalPlayerId ?? 0;

                foreach (var ent in MyEntities.GetEntities())
                {
                    if (!(ent is MyCubeGrid other) || other == grid) continue;
                    double dGrid = VRageMath.Vector3D.Distance(shipPos, other.WorldMatrix.Translation);
                    if (dGrid > 500) continue;

                    foreach (var b in other.GetFatBlocks<MyCubeBlock>())
                    {
                        if (!(b is IMyShipConnector conn) || !conn.IsWorking) continue;
                        if (conn.Status == MyShipConnectorStatus.Connected) continue;

                        var rel = b.GetUserRelationToOwner(playerId);
                        if (rel == VRage.Game.MyRelationsBetweenPlayerAndBlock.Enemies) continue;

                        string cName = string.IsNullOrEmpty(conn.CustomName)
                            ? other.DisplayName
                            : $"{other.DisplayName} - {conn.CustomName}";
                        double d = VRageMath.Vector3D.Distance(shipPos, conn.WorldMatrix.Translation);
                        lines.Add($"- Connector \"{cName}\" ({d:0}m)");
                        if (lines.Count >= 15) break;
                    }
                    if (lines.Count >= 15) break;
                }

                if (lines.Count == 0) return "";
                var sb = new StringBuilder();
                sb.AppendLine("Dockable Connectors:");
                foreach (var l in lines) sb.AppendLine(l);
                return sb.ToString();
            }
            catch { return ""; }
        }

        // Inspección de schema + valores de un bloque (para el LLM)
        private string InspectBlockSchemaAndValues(MyCubeGrid grid, string blockQuery)
        {
            if (grid == null || string.IsNullOrWhiteSpace(blockQuery))
                return "InspectBlock: no grid or query";

            var block = FindBlockByCodeOrName(grid, blockQuery);
            if (block == null)
                return $"InspectBlock: bloque '{blockQuery}' no encontrado";

            var tb = block as IMyTerminalBlock;
            if (tb == null)
                return $"InspectBlock: '{blockQuery}' no es un bloque terminal";

            var sb = new StringBuilder();
            sb.AppendLine($"Block '{tb.CustomName}' (subtype='{block.BlockDefinition?.Id.SubtypeName}'):");

            try
            {
                var props = new List<ITerminalProperty>();
                tb.GetProperties(props, null);
                foreach (var p in props)
                {
                    try
                    {
                        string val = "(n/a)";
                        switch (p.TypeName)
                        {
                            case "Boolean": val = p.AsBool().GetValue(tb).ToString(); break;
                            case "Float": val = p.AsFloat().GetValue(tb).ToString("0.##"); break;
                            case "Color":
                                var c = p.AsColor().GetValue(tb);
                                val = $"{c.R},{c.G},{c.B}";
                                break;
                            case "Int64":
                            case "Enum":
                                var ip = p as ITerminalProperty<long>;
                                if (ip != null) val = ip.GetValue(tb).ToString();
                                break;
                            case "String":
                                var sp = p as ITerminalProperty<string>;
                                if (sp != null) val = sp.GetValue(tb);
                                break;
                        }
                        sb.AppendLine($"  {p.Id} ({p.TypeName}) = {val}");
                    }
                    catch { }
                }
            }
            catch { }

            return sb.ToString();
        }

        // Inventario de un bloque (lista de items con cantidad)
        private string InspectBlockInventory(MyCubeGrid grid, string blockName)
        {
            if (grid == null || string.IsNullOrWhiteSpace(blockName))
                return "InspectInventory: no grid or query";

            if (blockName.Equals("ALL", StringComparison.OrdinalIgnoreCase) ||
                blockName.Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                var agg = GetInventoryAggregate(grid);
                var sb = new StringBuilder("Inventario total:\n");
                foreach (var kv in agg.Values.OrderByDescending(x => x.TotalAmount).Take(30))
                    sb.AppendLine($"  {kv.SubtypeId}: {kv.TotalAmount:0.##}");
                return sb.ToString();
            }

            var block = FindBlockByCodeOrName(grid, blockName);
            if (block == null)
                return $"InspectInventory: bloque '{blockName}' no encontrado";

            if (!block.HasInventory)
                return $"InspectInventory: '{blockName}' no tiene inventario";

            var inv = block.GetInventory(0);
            if (inv == null)
                return $"InspectInventory: '{blockName}' sin inventario";

            var sb2 = new StringBuilder($"Inventario de '{blockName}' (fill {(double)inv.CurrentVolume / Math.Max(1, (double)inv.MaxVolume) * 100:0}%):\n");
            for (int i = 0; i < inv.ItemCount; i++)
            {
                var it = inv.GetItemAt(i);
                if (it == null) continue;
                sb2.AppendLine($"  {it.Value.Type.SubtypeId}: {(double)it.Value.Amount:0.##}");
            }
            return sb2.ToString();
        }

        // Telemetría táctica (para el narrator / CHAT)
        private string BuildTacticalTelemetry(MyCubeGrid grid)
        {
            if (grid == null) return "";
            try
            {
                var blocks = GetConstructBlocks(grid).ToList();
                return BuildGridSummary(blocks);
            }
            catch { return ""; }
        }
    }
}
