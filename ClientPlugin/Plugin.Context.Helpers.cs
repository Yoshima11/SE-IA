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

        // Comprueba ambos lados: el conector puede estar en a o en b
        private static bool IsDockedViaConnector(MyCubeGrid a, MyCubeGrid b)
        {
            if (a == null || b == null || a == b) return false;
            try
            {
                if (HasConnectorTo(a, b)) return true;
                if (HasConnectorTo(b, a)) return true;
            }
            catch { }
            return false;
        }

        private static bool HasConnectorTo(MyCubeGrid from, MyCubeGrid to)
        {
            foreach (var block in from.GetFatBlocks<MyCubeBlock>())
            {
                if (block is IMyShipConnector conn && conn.Status == MyShipConnectorStatus.Connected)
                {
                    var other = conn.OtherConnector?.CubeGrid;
                    if (other != null && other.EntityId == to.EntityId)
                        return true;
                }
            }
            return false;
        }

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

        // Usa StopWords unificado de Plugin.Prompt.cs
        private HashSet<string> ExtractSearchTerms(string order)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(order)) return result;

            var lower = RemoveAccents(order.ToLowerInvariant());
            var tokens = lower.Split(new[] { ' ', ',', '.', '?', '¿', '!', '¡', ':', ';', '"', '\'', '\n', '\t' },
                StringSplitOptions.RemoveEmptyEntries);

            foreach (var tok in tokens)
            {
                if (tok.Length < 2) continue;
                if (StopWords.Contains(tok)) continue;
                result.Add(tok);
            }
            return result;
        }

        private bool HasTypeFilter(HashSet<string> searchTerms)
        {
            if (searchTerms == null || searchTerms.Count == 0) return false;

            // Si algún término es clave de KeywordSynonyms, es un filtro de tipo
            foreach (var t in searchTerms)
            {
                if (KeywordSynonyms.ContainsKey(t)) return true;
            }

            // También palabras clave de filtro que no están en KeywordSynonyms
            var filterWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "grupo", "grupos", "sensor", "sensores", "camara", "camaras",
                "textpanel", "bateria", "reactor", "reactores", "generador", "generadores",
                "refineria", "refinerias", "ensamblador", "ensambladores",
                "pantalla", "pantallas", "antena", "antenas", "baliza", "balizas",
                "temporizador", "temporizadores",
            };

            return searchTerms.Any(t => filterWords.Contains(t));
        }

        private int ScoreBlockForContext(MyCubeBlock b, HashSet<string> searchTerms)
        {
            if (b == null) return 0;
            int score = 50;

            var tb = b as IMyTerminalBlock;
            if (tb == null) return score;

            string name = (tb.CustomName ?? "").ToLowerInvariant();
            string subtype = "";
            try { subtype = (b.BlockDefinition.Id.SubtypeName ?? "").ToLowerInvariant(); } catch { }

            // Bonus condicional: solo si la orden menciona el tipo
            bool mentionsConnector = searchTerms != null && searchTerms.Any(t => t.Contains("conector") || t.Contains("connector"));
            bool mentionsGear = searchTerms != null && searchTerms.Any(t => t.Contains("tren") || t.Contains("landing") || t.Contains("ancla") || t.Contains("pata") || t.Contains("magnet"));
            bool mentionsCockpit = searchTerms != null && searchTerms.Any(t => t.Contains("cabina") || t.Contains("asiento") || t.Contains("cockpit") || t.Contains("seat"));
            bool mentionsRemote = searchTerms != null && searchTerms.Any(t => t.Contains("control") || t.Contains("remote") || t.Contains("antena"));

            if (b is IMyShipConnector && mentionsConnector) score += 30;
            if (b is IMyLandingGear && mentionsGear) score += 30;
            if (b is IMyCockpit && mentionsCockpit) score += 25;
            if (b is IMyRemoteControl && mentionsRemote) score += 25;
            if (b is IMyProgrammableBlock) score += 10;

            // Expandir searchTerms con sinónimos para puntuar
            if (searchTerms != null)
            {
                var expandedTerms = new HashSet<string>(searchTerms, StringComparer.OrdinalIgnoreCase);
                foreach (var term in searchTerms)
                {
                    if (KeywordSynonyms.TryGetValue(term, out var syns))
                        foreach (var syn in syns) expandedTerms.Add(syn);
                }

                foreach (var term in expandedTerms)
                {
                    if (name.Contains(term)) score += 40;
                    if (subtype.Contains(term)) score += 20;
                }
            }

            if (b.SlimBlock != null && !b.SlimBlock.IsFullIntegrity) score += 15;

            return score;
        }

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

            var firstBlock = allBlocks.FirstOrDefault(x => x != null);
            if (firstBlock == null) return "GridSummary [Empty]";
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

            double spd = 0;
            var shipCtrl = allBlocks.OfType<IMyShipController>().FirstOrDefault();
            if (shipCtrl?.CubeGrid is MyCubeGrid scg && scg.Physics != null)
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
            // Tamaño de la nave (bounding box en metros)
            try
            {
                var aabb = firstBlock.CubeGrid?.PositionComp.WorldAABB;
                if (aabb.HasValue)
                {
                    var size = aabb.Value.Size;
                    parts.Add($"Size:{size.X:0}x{size.Y:0}x{size.Z:0}m");
                }
            }
            catch { }
            // Distancia mínima a obstáculos cercanos (otros grids no acoplados)
            try
            {
                var pos2 = firstBlock.CubeGrid?.WorldMatrix.Translation ?? VRageMath.Vector3D.Zero;
                var sphere = new VRageMath.BoundingSphereD(pos2, 200.0);
                var nearby = new List<VRage.Game.Entity.MyEntity>();
                MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref sphere, nearby);
                double minClearance = 999.0;
                foreach (var ent in nearby)
                {
                    if (!(ent is MyCubeGrid other)) continue;
                    if (other == firstBlock.CubeGrid || other.IsPreview || other.Physics == null) continue;
                    if (MyCubeGridGroups.Static?.Mechanical?.GetGroup(firstBlock.CubeGrid)?.Nodes.Any(n => n.NodeData == other) == true)
                        continue;
                    if (IsDockedViaConnector(firstBlock.CubeGrid, other)) continue;
                    double d = other.PositionComp.WorldAABB.Distance(pos2);
                    if (d < minClearance) minClearance = d;
                }
                if (minClearance < 200.0)
                    parts.Add($"Clearance:{minClearance:0}m");
            }
            catch { }
            parts.Add($"Spd:{spd:0}m/s");
            parts.Add($"Grav:{(gravMag > 0.01 ? (gravMag / 9.81).ToString("0.0") + "G" : "0G")}");
            if (gravMag > 0.01)
            {
                double liftMaxT = (thrustUpN / gravMag) / 1000.0;
                parts.Add($"Lift:{massT:0}/{liftMaxT:0}t");
                parts.Add($"Alt:{alt:0}m");
            }
            parts.Add($"AutoMode:{_currentAutoMode}");

            return $"GridSummary [{string.Join("|", parts)}]";
        }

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

        private string BuildWeldTargetsContext(MyCubeGrid grid, string order)
        {
            if (grid == null || _weldTargetMap == null) return "";
            try
            {
                _weldTargetMap.Clear();
                var shipPos = grid.WorldMatrix.Translation;

                var nearbyWeldGrids = new List<MyCubeGrid>();
                var droneMechGrp = MyCubeGridGroups.Static?.Mechanical?.GetGroup(grid);
                foreach (var ent in MyEntities.GetEntities())
                {
                    if (!(ent is MyCubeGrid other) || other == grid || other.IsPreview || other.Physics == null) continue;
                    if (droneMechGrp?.Nodes.Any(n => n.NodeData == other) == true) continue;
                    if (VRageMath.Vector3D.Distance(shipPos, other.WorldMatrix.Translation) > 1500.0) continue;
                    nearbyWeldGrids.Add(other);
                }

                // 1) Primero reservar hasta 8 slots para bloques proyectados (CanBuild == OK)
                int projAdded = 0;
                foreach (var other in nearbyWeldGrids)
                {
                    if (projAdded >= 8) break;
                    foreach (var fb in other.GetFatBlocks<MyCubeBlock>())
                    {
                        if (!(fb is Sandbox.ModAPI.IMyProjector proj) || !proj.IsFunctional || !proj.Enabled) continue;
                        var pGrid = proj.ProjectedGrid;
                        if (pGrid == null) continue;
                        var pBlocks = new List<VRage.Game.ModAPI.IMySlimBlock>();
                        pGrid.GetBlocks(pBlocks);
                        foreach (var pSlim in pBlocks)
                        {
                            if (projAdded >= 8) break;
                            if (proj.CanBuild(pSlim, true) != Sandbox.ModAPI.BuildCheckResult.OK) continue;
                            var wpPos = pGrid.GridIntegerToWorld(pSlim.Position);
                            var rootCell = other.WorldToGridInteger(wpPos);
                            string pCode = $"WP{(Math.Abs(pSlim.Position.X * 73 + pSlim.Position.Y * 31 + pSlim.Position.Z * 17)) % 900 + 100}";
                            if (_weldTargetMap.ContainsKey(pCode)) continue;
                            string pLbl = "[PROJ] " + (pSlim.BlockDefinition?.DisplayNameText ?? pSlim.BlockDefinition?.Id.SubtypeName ?? "Bloque");
                            var pMiss = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                            pSlim.GetMissingComponents(pMiss);
                            _weldTargetMap[pCode] = new WeldTargetInfo
                            {
                                Code = pCode,
                                BlockLabel = pLbl,
                                GridName = other.DisplayName,
                                GridId = other.EntityId,
                                Distance = VRageMath.Vector3D.Distance(shipPos, wpPos),
                                Integrity = 0f,
                                Missing = pMiss,
                                GridPos = rootCell
                            };
                            projAdded++;
                        }
                    }
                }

                // 2) Completar hasta 15 targets con bloques reales incompletos
                foreach (var other in nearbyWeldGrids)
                {

                    foreach (VRage.Game.ModAPI.IMySlimBlock slim in other.GetBlocks())
                    {
                        if (slim.IsFullIntegrity) continue;
                        var missing = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                        slim.GetMissingComponents(missing);

                        // Código estable por EntityId: W123 siempre apunta al mismo bloque físico
                        string code = $"W{(slim.FatBlock?.EntityId ?? other.EntityId) % 1000}";
                        var tb = slim.FatBlock as IMyTerminalBlock;
                        string label = !string.IsNullOrEmpty(tb?.CustomName)
                            ? tb.CustomName
                            : (slim.BlockDefinition?.DisplayNameText ?? slim.BlockDefinition?.Id.SubtypeName ?? "Bloque");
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
                    if (_weldTargetMap.Count < 15)
                    {
                        var projBlocks = new List<VRage.Game.ModAPI.IMySlimBlock>();
                        foreach (var pb in other.GetFatBlocks<MyCubeBlock>())
                        {
                            if (!(pb is Sandbox.ModAPI.IMyProjector proj) || !proj.IsWorking || proj.ProjectedGrid == null) continue;
                            projBlocks.Clear();
                            proj.ProjectedGrid.GetBlocks(projBlocks);
                            foreach (var pSlim in projBlocks)
                            {
                                if (pSlim == null) continue;
                                if (proj.CanBuild(pSlim, true) != Sandbox.ModAPI.BuildCheckResult.OK) continue;
                                var pMissing = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                                var pDef = pSlim.BlockDefinition as Sandbox.Definitions.MyCubeBlockDefinition;
                                if (pDef?.Components != null && pDef.Components.Length > 0 && pDef.Components[0]?.Definition != null)
                                    pMissing[pDef.Components[0].Definition.Id.SubtypeName] = pDef.Components[0].Count;
                                string pCode = $"WP{Math.Abs((pSlim.Position.GetHashCode() ^ (int)(other.EntityId & 0xFFFF)) % 1000)}";
                                if (_weldTargetMap.ContainsKey(pCode)) continue;
                                string pLabel = pDef?.DisplayNameText ?? pSlim.BlockDefinition?.Id.SubtypeName ?? "Proyectado";
                                double pDist = VRageMath.Vector3D.Distance(shipPos, proj.ProjectedGrid.GridIntegerToWorld(pSlim.Position));
                                _weldTargetMap[pCode] = new WeldTargetInfo
                                {
                                    Code = pCode,
                                    BlockLabel = $"[PROJ] {pLabel}",
                                    GridName = other.DisplayName,
                                    GridId = other.EntityId,
                                    Distance = pDist,
                                    Integrity = 0f,
                                    Missing = pMissing,
                                    GridPos = pSlim.Position
                                };
                                if (_weldTargetMap.Count >= 15) break;
                            }
                            if (_weldTargetMap.Count >= 15) break;
                        }
                    }
                    if (_weldTargetMap.Count >= 15) break;
                }

                if (_weldTargetMap.Count == 0)
                {
                    Dbg($"[context] BuildWeldTargetsContext: 0 weld targets found near '{grid.DisplayName}'");
                    return "";
                }
                Dbg($"[context] BuildWeldTargetsContext: {_weldTargetMap.Count} weld targets found");
                var sb = new StringBuilder();
                sb.AppendLine("## WELD (choose a W1, W2... based on Needs vs ShipHas and Accessible)");
                sb.AppendLine("Each entry: Code [Label|Integrity%] on Grid (dist) -> Needs: components | ShipHas: yes/no | Accessible: yes/no");
                foreach (var kv in _weldTargetMap)
                {
                    var wt = kv.Value;
                    string needs = wt.Missing != null && wt.Missing.Count > 0
                        ? string.Join(", ", wt.Missing.Select(m => $"{m.Key}:{m.Value}"))
                        : "none";
                    string shipHas = "yes";
                    if (wt.Missing != null && wt.Missing.Count > 0)
                    {
                        foreach (var m in wt.Missing)
                        {
                            double have = 0;
                            foreach (var b in GetConstructBlocks(grid))
                            {
                                if (!b.HasInventory) continue;
                                for (int ii = 0; ii < b.InventoryCount; ii++)
                                {
                                    var inv = b.GetInventory(ii);
                                    if (inv == null) continue;
                                    for (int jj = 0; jj < inv.ItemCount; jj++)
                                    {
                                        var it = inv.GetItemAt(jj);
                                        if (it == null) continue;
                                        if (it.Value.Type.SubtypeId.Equals(m.Key, StringComparison.OrdinalIgnoreCase))
                                            have += (double)it.Value.Amount;
                                    }
                                }
                            }
                            if (have < m.Value) { shipHas = $"no ({m.Key}: have {have:0}, need {m.Value})"; break; }
                        }
                    }
                    bool accessible = false;
                    try
                    {
                        var blockPos = wt.GridPos ?? default;
                        var grid2 = MyEntities.GetEntityById(wt.GridId) as MyCubeGrid;
                        if (grid2 != null)
                        {
                            var dirs = new[]
                            {
                                VRageMath.Vector3I.Up, VRageMath.Vector3I.Down, VRageMath.Vector3I.Left,
                                VRageMath.Vector3I.Right, VRageMath.Vector3I.Forward, VRageMath.Vector3I.Backward
                            };
                            foreach (var d in dirs)
                            {
                                var neighbor = grid2.GetCubeBlock(blockPos + d);
                                if (neighbor == null) { accessible = true; break; }
                            }
                        }
                    }
                    catch { }
                    sb.AppendLine($"- {wt.Code} [{wt.BlockLabel}|{wt.Integrity * 100f:0}%] on Grid \"{wt.GridName}\" ({wt.Distance:0}m) -> Needs: {needs} | ShipHas: {shipHas} | Accessible: {accessible}");
                }
                return sb.ToString();
            }
            catch (Exception ex)
            {
                Dbg($"[context] BuildWeldTargetsContext ERROR: {ex.GetType().Name}: {ex.Message}");
                return "";
            }
        }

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
