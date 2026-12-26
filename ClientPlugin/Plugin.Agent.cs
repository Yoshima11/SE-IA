using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Sandbox.Game.Entities;
using Sandbox.ModAPI.Ingame;
using VRage;
using VRage.Game.ModAPI.Ingame;

namespace ClientPlugin
{
    public partial class Plugin
    {
        private sealed class ActiveMission
        {
            public string Goal;
            public string TargetGridName;
            public long TargetGridId;
            public int StepCount;
            public const int MaxSteps = 12;
            public readonly List<string> Trace = new();
            public readonly Queue<string> PendingStepJsons = new();
            public bool WaitingForPb;
            public bool WaitingForWeld;
            public bool WaitingForGrind;
            public bool WaitingForApproach;
            public long WeldTargetGridId;
            public long GrindTargetGridId;
            public string WeldTargetGridName;
            public string GrindTargetGridName;
            public DateTime NextWorkCheckUtc = DateTime.MinValue;
            public DateTime ApproachDeadlineUtc = DateTime.MaxValue;
            public string WeldTargetCode;
            public string GrindTargetCode;
            public VRageMath.Vector3I? WeldSingleBlockPos;
            public VRageMath.Vector3I? GrindSingleBlockPos;
        }

        private sealed class WeldTargetInfo
        {
            public string Code;
            public string BlockLabel;
            public string GridName;
            public long GridId;
            public double Distance;
            public float Integrity;
            public Dictionary<string, int> Missing;
            public VRageMath.Vector3I? GridPos;
        }

private readonly Dictionary<string, WeldTargetInfo> _weldTargetMap = new(StringComparer.OrdinalIgnoreCase);
        private ActiveMission _mission;

        // ============ GRIND_STEP / WELD_STEP: proximidad y helpers ============
        private const double GrindProximityMeters = 100.0;
        private const double WeldProximityMeters  = 100.0;
        private const double ApproachOffsetMeters = 0.0;
        private const int    ApproachTimeoutSec   = 60;

        private void StartMission(string goal, MyCubeGrid grid)
        {
            _mission = new ActiveMission
            {
                Goal = goal,
                TargetGridName = grid.DisplayName,
                TargetGridId = grid.EntityId,
                StepCount = 0
            };
            ScheduleAgentStep(grid, "");
        }

        private void AbortMission(string reason = null)
        {
            _mission = null;
            _activeSequences.Clear();
            _currentAutoMode = "NONE";
            if (!string.IsNullOrEmpty(reason))
                ShowChat(reason);
        }

        private void ScheduleAgentStep(MyCubeGrid grid, string latestObservation)
        {
            if (_mission == null || grid == null || _inferenceBusy) return;

            if (_mission.StepCount >= ActiveMission.MaxSteps)
            {
                AbortMission("SeAI: Límite de pasos alcanzado en la misión actual. Sistemas estabilizados.");
                SendBatchToPb(new List<string> { "STOP" }, grid.DisplayName);
                return;
            }

            if (!string.IsNullOrWhiteSpace(latestObservation))
            {
                _mission.Trace.Add($"Step {_mission.StepCount} result: {latestObservation}");
                if (_mission.Trace.Count > 6)
                    _mission.Trace.RemoveAt(0);
            }

            _mission.StepCount++;
            _inferenceBusy = true;

            string goalSnapshot = _mission.Goal;
            string gridName = grid.DisplayName;
            long gridId = grid.EntityId;
            int stepNum = _mission.StepCount;
            string contextSnapshot = BuildAgentEnvironmentContext(grid, goalSnapshot);
            string traceBlock = _mission.Trace.Count > 0 ? string.Join("\n", _mission.Trace) : "";

            Task.Run(() =>
            {
                try
                {
                    string planJson = PlanActions(goalSnapshot, contextSnapshot, gridId, traceBlock);
                    _lastPlanJson = planJson;
                    _ordersWithValidJson++;
                    DetectHallucination(planJson);
                    Dbg($"[agent step {stepNum}] {planJson}");
                    _planQueue.Enqueue((planJson, goalSnapshot, gridName, stepNum, traceBlock));
                }
                catch (Exception ex)
                {
                    Dbg("ERROR agent task: " + ex);
                    _mission = null;
                }
                finally
                {
                    _inferenceBusy = false;
                }
            });
        }

        private void ProcessActiveMission()
        {
            if (_mission == null || _inferenceBusy || _mission.WaitingForPb) return;

            // Si estamos en medio de un paso continuo de soldadura (WELD_STEP), supervisarlo
            if (_mission.WaitingForWeld)
            {
                var now = DateTime.UtcNow;
                if (now < _mission.NextWorkCheckUtc) return;
                _mission.NextWorkCheckUtc = now.AddMilliseconds(450);

                var (_, droneGrid) = FindTarget(_mission.TargetGridName, silent: true);
                var targetGrid = MyEntities.GetEntityById(_mission.WeldTargetGridId) as MyCubeGrid;
                if (droneGrid == null || targetGrid == null)
                {
                    SendBatchToPb(new List<string> { "STOP" }, _mission.TargetGridName);
                    AbortMission("SeAI: Estructura o nave no disponible. Operación detenida.");
                    return;
                }

                var nextBlock = FindNextWeldableBlock(droneGrid, targetGrid, out var missingDict, _mission.WeldSingleBlockPos);
                if (nextBlock == null)
                {
                    string finishedLabel = !string.IsNullOrEmpty(_mission.WeldTargetCode)
                        ? $"Target {_mission.WeldTargetCode} on '{targetGrid.DisplayName}'"
                        : $"All accessible blocks on '{targetGrid.DisplayName}'";
                    _mission.WaitingForWeld = false;
                    _mission.WaitingForApproach = false;
                    _mission.WeldSingleBlockPos = null;
                    _mission.WeldTargetCode = "";
                    _currentAutoMode = "NONE";
                    SendBatchToPb(new List<string> { "STOP" }, droneGrid.DisplayName);
                    ScheduleAgentStep(droneGrid, $"WELD_STEP finished: {finishedLabel} is now 100% welded.");
                    return;
                }

                // Verificar inventario real (usando clave completa MyObjectBuilder_Component/<Subtype>)
                var droneInv = GetInventoryAggregate(droneGrid);
                var shortage = new List<string>();
                foreach (var kv in missingDict)
                {
                    double have = droneInv.TryGetValue($"MyObjectBuilder_Component/{kv.Key}", out var entry) ? entry.TotalAmount : 0;
                    if (have < kv.Value)
                        shortage.Add($"{kv.Key} (have {have:0}, need {kv.Value})");
                }

                if (shortage.Count > 0)
                {
                    _mission.WaitingForWeld = false;
                    _mission.WaitingForApproach = false;
                    _currentAutoMode = "NONE";
                    SendBatchToPb(new List<string> { "STOP" }, droneGrid.DisplayName);
                    ScheduleAgentStep(droneGrid,
                        $"WELD_STEP paused due to missing components on ship: {string.Join(", ", shortage)}. " +
                        $"Nearest dockable connector can be used to restock.");
                    return;
                }

                var (blkPos, approachNormal) = nextBlock.Value;
                var shipPos = GetShipPos(droneGrid);
                var planetUp = GetPlanetUp(droneGrid);
                double horizDist = HorizontalDistance(shipPos, blkPos, planetUp);

                // Puerta de proximidad: si la nave está lejos, navegar primero
                if (horizDist > WeldProximityMeters)
                {
                    if (_mission.WaitingForApproach && now < _mission.ApproachDeadlineUtc)
                        return;

                    var approachPos = blkPos + approachNormal * ApproachOffsetMeters;
                    var ic = System.Globalization.CultureInfo.InvariantCulture;
                    SendBatchToPb(new List<string>
                    {
                        $"NAVIGATE|weld_approach|" +
                        $"{approachPos.X.ToString("0.###", ic)}|" +
                        $"{approachPos.Y.ToString("0.###", ic)}|" +
                        $"{approachPos.Z.ToString("0.###", ic)}|" +
                        $"50|5|10"
                    }, droneGrid.DisplayName);

                    _mission.WaitingForApproach = true;
                    _mission.ApproachDeadlineUtc = now.AddSeconds(ApproachTimeoutSec);
                    _currentAutoMode = "NAVIGATE_PLANET";
                    return;
                }
                else
                {
                    _mission.WaitingForApproach = false;
                }

                var ic2 = System.Globalization.CultureInfo.InvariantCulture;
                _currentAutoMode = "WELD";
                SendBatchToPb(new List<string>
                {
                    $"WELD_POS|{blkPos.X.ToString("0.###", ic2)}|{blkPos.Y.ToString("0.###", ic2)}|{blkPos.Z.ToString("0.###", ic2)}|" +
                    $"{approachNormal.X.ToString("0.###", ic2)}|{approachNormal.Y.ToString("0.###", ic2)}|{approachNormal.Z.ToString("0.###", ic2)}"
                }, droneGrid.DisplayName);
            }

            // Iteración bloque a bloque de molienda (GRIND_STEP)
            if (_mission.WaitingForGrind)
            {
                var now = DateTime.UtcNow;
                if (now < _mission.NextWorkCheckUtc) return;
                _mission.NextWorkCheckUtc = now.AddMilliseconds(500);

                var (_, droneGrid) = FindTarget(_mission.TargetGridName, silent: true);
                var targetGrid = MyEntities.GetEntityById(_mission.GrindTargetGridId) as MyCubeGrid;
                if (droneGrid == null || targetGrid == null)
                {
                    SendBatchToPb(new List<string> { "STOP" }, _mission.TargetGridName);
                    AbortMission("SeAI: Estructura o nave no disponible. Operación detenida.");
                    return;
                }

                // Cortar si el inventario se llena (>90%) → devolver control al LLM
                double cargoPct = GetCargoFillPct(droneGrid);
                if (cargoPct >= 90.0)
                {
                    _mission.WaitingForGrind = false;
                    _mission.WaitingForApproach = false;
                    _currentAutoMode = "NONE";
                    SendBatchToPb(new List<string> { "STOP" }, droneGrid.DisplayName);
                    ScheduleAgentStep(droneGrid,
                        $"GRIND_STEP stopped: cargo at {cargoPct:0}%. Need to unload with MOVE before continuing.");
                    return;
                }

                var nextBlock = FindNextGrindableBlock(droneGrid, targetGrid, _mission.GrindSingleBlockPos);
                if (nextBlock == null)
                {
                    _mission.WaitingForGrind = false;
                    _mission.WaitingForApproach = false;
                    _mission.GrindSingleBlockPos = null;
                    _mission.GrindTargetCode = "";
                    _currentAutoMode = "NONE";
                    SendBatchToPb(new List<string> { "STOP" }, droneGrid.DisplayName);
                    ScheduleAgentStep(droneGrid, $"GRIND_STEP finished: '{targetGrid.DisplayName}' fully ground.");
                    return;
                }

                var (blkPos, approachNormal) = nextBlock.Value;
                var shipPos = GetShipPos(droneGrid);
                var planetUp = GetPlanetUp(droneGrid);
                double horizDist = HorizontalDistance(shipPos, blkPos, planetUp);

                // Puerta de proximidad: si la nave está lejos, navegar primero
                if (horizDist > GrindProximityMeters)
                {
                    if (_mission.WaitingForApproach && now < _mission.ApproachDeadlineUtc)
                        return;

                    var approachPos = blkPos + approachNormal * ApproachOffsetMeters;
                    var ic = System.Globalization.CultureInfo.InvariantCulture;
                    SendBatchToPb(new List<string>
                    {
                        $"NAVIGATE|grind_approach|" +
                        $"{approachPos.X.ToString("0.###", ic)}|" +
                        $"{approachPos.Y.ToString("0.###", ic)}|" +
                        $"{approachPos.Z.ToString("0.###", ic)}|" +
                        $"50|5|10"
                    }, droneGrid.DisplayName);

                    _mission.WaitingForApproach = true;
                    _mission.ApproachDeadlineUtc = now.AddSeconds(ApproachTimeoutSec);
                    _currentAutoMode = "NAVIGATE_PLANET";
                    return;
                }
                else
                {
                    _mission.WaitingForApproach = false;
                }

                var ic2 = System.Globalization.CultureInfo.InvariantCulture;
                _currentAutoMode = "GRIND";
                SendBatchToPb(new List<string>
                {
                    $"GRIND_POS|" +
                    $"{blkPos.X.ToString("0.###", ic2)}|{blkPos.Y.ToString("0.###", ic2)}|{blkPos.Z.ToString("0.###", ic2)}|" +
                    $"{approachNormal.X.ToString("0.###", ic2)}|{approachNormal.Y.ToString("0.###", ic2)}|{approachNormal.Z.ToString("0.###", ic2)}|" +
                    $"block_{_mission.GrindSingleBlockPos}"
                }, droneGrid.DisplayName);
            }
        }

        private string BuildAgentEnvironmentContext(MyCubeGrid grid, string goal)
        {
            var sb = new StringBuilder();
            sb.AppendLine(BuildBlocksList(grid, goal));

            // Estado de acoplamiento actual
            var connectedConn = GetConstructBlocks(grid).OfType<IMyShipConnector>()
                .FirstOrDefault(c => c.Status == MyShipConnectorStatus.Connected);
            if (connectedConn != null)
            {
                string dockedGridName = connectedConn.OtherConnector?.CubeGrid?.DisplayName ?? "Estructura conectada";
                sb.AppendLine($"DockedState: CONNECTED via '{connectedConn.CustomName}' to '{dockedGridName}'");
            }
            else
            {
                sb.AppendLine("DockedState: FREE (not docked)");
            }

            // Resumen compacto de componentes en la nave (y en la base si está acoplada)
            var shipInv = GetInventoryAggregate(grid);
            var shipComps = shipInv.Values
                .Where(x => x.TypeId.Contains("Component"))
                .OrderByDescending(x => x.TotalAmount)
                .Take(12)
                .Select(x => $"{x.SubtypeId}:{x.TotalAmount:0}");
            sb.AppendLine("ShipComponents: " + (shipComps.Any() ? string.Join(", ", shipComps) : "none"));

            if (connectedConn?.OtherConnector?.CubeGrid is MyCubeGrid dockedGrid)
            {
                var baseInv = BuildInventoryAggregate(dockedGrid);
                var baseComps = baseInv.Values
                    .Where(x => x.TypeId.Contains("Component"))
                    .OrderByDescending(x => x.TotalAmount)
                    .Take(12)
                    .Select(x => $"{x.SubtypeId}:{x.TotalAmount:0}");
                sb.AppendLine($"DockedGridComponents ('{dockedGrid.DisplayName}'): " + (baseComps.Any() ? string.Join(", ", baseComps) : "none"));
            }

            return sb.ToString().TrimEnd();
        }

        private string InspectWorkTarget(MyCubeGrid droneGrid, string targetQuery)
        {
            string rawTarget = (targetQuery ?? "").Trim();
            if (!string.IsNullOrEmpty(rawTarget) && _weldTargetMap.TryGetValue(rawTarget, out var specificTarget))
            {
                string needs = specificTarget.Missing.Count > 0
                    ? string.Join(", ", specificTarget.Missing.Select(k => $"{k.Key}:{k.Value}"))
                    : "none";
                return $"WorkInspection {specificTarget.Code} [{specificTarget.BlockLabel}] on '{specificTarget.GridName}' (dist={specificTarget.Distance:0}m): NeededComponents=[{needs}]";
            }

            string q = NormalizeForMatch(rawTarget);
            if (q == "0" || q == "auto") q = "";

            var myPos = droneGrid.WorldMatrix.Translation;
            MyCubeGrid bestGrid = null;
            double bestDist = double.MaxValue;

            foreach (var ent in MyEntities.GetEntities())
            {
                if (!(ent is MyCubeGrid otherGrid) || otherGrid == droneGrid) continue;
                if (MyCubeGridGroups.Static?.Mechanical?.GetGroup(droneGrid)?.Nodes.Any(n => n.NodeData == otherGrid) == true)
                    continue;

                double dist = VRageMath.Vector3D.Distance(myPos, otherGrid.WorldMatrix.Translation);
                if (dist > 1500.0) continue;

                string gNorm = NormalizeForMatch(otherGrid.DisplayName);
                if (!string.IsNullOrEmpty(q) && !gNorm.Contains(q)) continue;

                bool hasWork = otherGrid.GetBlocks().Any(s => !s.IsFullIntegrity) ||
                               otherGrid.GetFatBlocks<MyCubeBlock>().OfType<Sandbox.ModAPI.IMyProjector>()
                                   .Any(p => p.IsWorking && p.ProjectedGrid != null);
                if (!hasWork) continue;

                if (dist < bestDist) { bestDist = dist; bestGrid = otherGrid; }
            }

            if (bestGrid == null)
                return $"No incomplete blocks or active projections found near '{targetQuery}'.";

            var totalMissing = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int incompleteCount = 0;
            int buildableProjCount = 0;

            foreach (VRage.Game.ModAPI.IMySlimBlock slim in bestGrid.GetBlocks())
            {
                if (slim.IsFullIntegrity) continue;
                incompleteCount++;
                slim.GetMissingComponents(totalMissing);
            }

            var projBlocks = new List<VRage.Game.ModAPI.IMySlimBlock>();
            foreach (var b in bestGrid.GetFatBlocks<MyCubeBlock>())
            {
                if (!(b is Sandbox.ModAPI.IMyProjector proj) || !proj.IsWorking || proj.ProjectedGrid == null) continue;
                projBlocks.Clear();
                proj.ProjectedGrid.GetBlocks(projBlocks);
                foreach (var pSlim in projBlocks)
                {
                    if (proj.CanBuild(pSlim, true) != Sandbox.ModAPI.BuildCheckResult.OK) continue;
                    buildableProjCount++;
                    var def = pSlim.BlockDefinition as Sandbox.Definitions.MyCubeBlockDefinition;
                    if (def?.Components != null && def.Components.Length > 0)
                    {
                        string sub = def.Components[0].Definition.Id.SubtypeName;
                        totalMissing[sub] = totalMissing.TryGetValue(sub, out int cur) ? cur + def.Components[0].Count : def.Components[0].Count;
                    }
                }
            }

            string reqList = totalMissing.Count > 0
                ? string.Join(", ", totalMissing.Take(8).Select(k => $"{k.Key}:{k.Value}"))
                : "none";

            return $"WorkInspection '{bestGrid.DisplayName}' (dist={bestDist:0}m): IncompleteReal={incompleteCount}, BuildableProjected={buildableProjCount}, NeededComponents=[{reqList}]";
        }

        // ============ Helpers de proximidad y grind ============

        private static VRageMath.Vector3D GetShipPos(MyCubeGrid grid)
        {
            var controller = grid.GetFatBlocks<MyCubeBlock>()
                .OfType<Sandbox.ModAPI.Ingame.IMyShipController>()
                .FirstOrDefault();
            if (controller != null) return controller.GetPosition();
            return grid.WorldMatrix.Translation;
        }

        private static double GetCargoFillPct(MyCubeGrid grid)
        {
            double total = 0, used = 0;
            foreach (var b in grid.GetFatBlocks<MyCubeBlock>().Where(b => b.HasInventory))
            {
                var inv = b.GetInventory(0);
                if (inv == null) continue;
                total += (double)inv.MaxVolume;
                used  += (double)inv.CurrentVolume;
            }
            return total > 0 ? (used / total) * 100.0 : 0.0;
        }

        private static double HorizontalDistance(VRageMath.Vector3D a, VRageMath.Vector3D b, VRageMath.Vector3D up)
        {
            var d = a - b;
            var vert = VRageMath.Vector3D.Dot(d, up) * up;
            return (d - vert).Length();
        }

        private static VRageMath.Vector3D GetPlanetUp(MyCubeGrid grid)
        {
            var grav = Sandbox.Game.GameSystems.MyGravityProviderSystem
                .CalculateNaturalGravityInPoint(grid.WorldMatrix.Translation);
            return grav.LengthSquared() > 0.01
                ? -VRageMath.Vector3D.Normalize(grav)
                : grid.WorldMatrix.Up;
        }

        private (VRageMath.Vector3D pos, VRageMath.Vector3D normal)? FindNextGrindableBlock(
            MyCubeGrid droneGrid,
            MyCubeGrid targetGrid,
            VRageMath.Vector3I? previousTarget)
        {
            // Reintentar bloque anterior si sigue existiendo
            if (previousTarget.HasValue)
            {
                var prev = FindBlockAt(targetGrid, previousTarget.Value);
                if (prev != null && !prev.IsDestroyed)
                {
                    var prevPos = targetGrid.GridIntegerToWorld(prev.Position);
                    var shipPos = GetShipPos(droneGrid);
                    var toShip = shipPos - prevPos;
                    var prevNormal = toShip.LengthSquared() > 0.01
                        ? VRageMath.Vector3D.Normalize(toShip)
                        : VRageMath.Vector3D.Up;
                    return (prevPos, prevNormal);
                }
            }

            var shipPos2 = GetShipPos(droneGrid);
            VRage.Game.ModAPI.IMySlimBlock closest = null;
            double closestDist = double.MaxValue;

            foreach (var slim in targetGrid.GetBlocks())
            {
                if (slim == null || slim.IsDestroyed) continue;
                var wpos = targetGrid.GridIntegerToWorld(slim.Position);
                double d = VRageMath.Vector3D.Distance(shipPos2, wpos);
                if (d < closestDist) { closestDist = d; closest = slim; }
            }

            if (closest == null) return null;

            var pos = targetGrid.GridIntegerToWorld(closest.Position);
            var toShip2 = shipPos2 - pos;
            var normal = toShip2.LengthSquared() > 0.01
                ? VRageMath.Vector3D.Normalize(toShip2)
                : VRageMath.Vector3D.Up;
            return (pos, normal);
        }

        private static VRage.Game.ModAPI.IMySlimBlock FindBlockAt(MyCubeGrid grid, VRageMath.Vector3I cellPos)
        {
            foreach (var slim in grid.GetBlocks())
                if (slim.Position == cellPos) return slim;
            return null;
        }
    }
}
