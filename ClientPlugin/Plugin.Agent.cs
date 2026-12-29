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
            // Detener IA nativa si estaba activa
            if (_activeNativeFlight != null)
            {
                var grid = MyEntities.GetEntityById(_activeNativeFlight.GridId) as MyCubeGrid;
                if (grid != null) StopNativeAi(grid);
                _activeNativeFlight = null;
            }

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
                if (!string.IsNullOrWhiteSpace(latestObservation) &&
                    (latestObservation.Contains("shortage") || latestObservation.Contains("paused") || latestObservation.Contains("restock")))
                {
                    _mission.StepCount = 0;
                    Dbg("[mission] StepCount reset por shortage, no se aborta");
                }
                else
                {
                    AbortMission("SeAI: Límite de pasos alcanzado en la misión actual. Sistemas estabilizados.");
                    SendBatchToPb(new List<string> { "STOP" }, grid.DisplayName);
                    return;
                }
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
                    AbortMission("Error de inferencia. Misión abortada.");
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

            if (_mission.WaitingForGrind)
            {
                var now = DateTime.UtcNow;
                if (now < _mission.NextWorkCheckUtc) return;
                _mission.NextWorkCheckUtc = now.AddMilliseconds(350);

                var (_, droneGrid) = FindTarget(_mission.TargetGridName, silent: true);
                var targetGrid = MyEntities.GetEntityById(_mission.GrindTargetGridId) as MyCubeGrid;
                if (droneGrid == null || targetGrid == null)
                {
                    if (droneGrid != null) StopNativeAi(droneGrid);
                    AbortMission("SeAI: Estructura o nave no disponible. Operación detenida.");
                    return;
                }

                if (GetCargoFillPct(droneGrid) >= 92.0)
                {
                    _mission.WaitingForGrind = false;
                    _mission.WaitingForApproach = false;
                    _currentAutoMode = "NONE";
                    StopNativeAi(droneGrid);
                    ScheduleAgentStep(droneGrid, "GRIND_STEP paused: ship cargo is >= 92% full. Unload to base before resuming.");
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
                    StopNativeAi(droneGrid);
                    if (_mission.PendingStepJsons.Count > 0)
                    {
                        string next = _mission.PendingStepJsons.Dequeue();
                        ExecuteSinglePlanStep($"[{next}]", droneGrid, out _);
                        return;
                    }
                    ScheduleAgentStep(droneGrid, $"GRIND_STEP finished: '{targetGrid.DisplayName}' completely dismantled.");
                    return;
                }

                var (blkPos, approachNormal) = nextBlock.Value;
                var workPos = FindClearWorkPosition(droneGrid, targetGrid, blkPos, approachNormal, isWeld: false);

                var gravWork = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(workPos);
                var upWork = gravWork.LengthSquared() > 0.01 ? -VRageMath.Vector3D.Normalize(gravWork) : droneGrid.WorldMatrix.Up;

                bool targetChanged = _activeNativeFlight == null ||
                                     _activeNativeFlight.Mode != "GRIND" ||
                                     !_activeNativeFlight.WorkBlockPos.HasValue ||
                                     VRageMath.Vector3D.DistanceSquared(_activeNativeFlight.WorkBlockPos.Value, blkPos) > 0.1;

                if (targetChanged)
                {
                    double moveDist = VRageMath.Vector3D.Distance(GetShipPos(droneGrid), workPos);
                    if (moveDist > 4.0)
                    {
                        var hopPos = workPos + upWork * 4.5;
                        var finalWp = new[] { new Sandbox.ModAPI.Ingame.MyWaypointInfo("Moliendo", workPos) };
                        SetNativeAiWaypoint(droneGrid, hopPos, "GrindHop", 10f, true, true, 0f, out _, customWaypoints: finalWp, flightModeTag: "GRIND", targetGridId: targetGrid.EntityId);
                    }
                    else
                    {
                        SetNativeAiWaypoint(droneGrid, workPos, "Moliendo", 8f, true, true, 0f, out _, flightModeTag: "GRIND", targetGridId: targetGrid.EntityId);
                    }
                }

                if (_activeNativeFlight != null)
                {
                    _activeNativeFlight.FinalTargetPos = workPos;
                    _activeNativeFlight.WorkBlockPos = blkPos;
                    _activeNativeFlight.WorkTargetGridId = targetGrid.EntityId;
                    _activeNativeFlight.IsWeldWork = false;
                }
            }

            if (_mission.WaitingForWeld)
            {
                var now = DateTime.UtcNow;
                if (now < _mission.NextWorkCheckUtc) return;
                _mission.NextWorkCheckUtc = now.AddMilliseconds(350);

                var (_, droneGrid) = FindTarget(_mission.TargetGridName, silent: true);
                var targetGrid = MyEntities.GetEntityById(_mission.WeldTargetGridId) as MyCubeGrid;
                if (droneGrid == null || targetGrid == null)
                {
                    if (droneGrid != null) StopNativeAi(droneGrid);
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
                    StopNativeAi(droneGrid);
                    if (_mission.PendingStepJsons.Count > 0)
                    {
                        string next = _mission.PendingStepJsons.Dequeue();
                        Dbg($"[chain] WELD_STEP completed, desencolando: {next}");
                        ExecuteSinglePlanStep($"[{next}]", droneGrid, out _);
                        return;
                    }
                    ScheduleAgentStep(droneGrid, $"WELD_STEP finished: {finishedLabel} is now 100% welded.");
                    return;
                }

                // Fijar WeldSingleBlockPos al bloque actual si no estaba fijado.
                // Antes, si _mission.WeldSingleBlockPos era null (LLM pidió "base-P" sin
                // código Wn), FindNextWeldableBlock devolvía el bloque más cercano con
                // componentes. Si la nave se quedaba sin componentes, devolvía OTRO bloque,
                // la nave cambiaba de objetivo y se bloqueaba. Ahora la nave se queda en
                // el bloque actual hasta completarlo (o hasta que el shortage check pida
                // DOCK + TRANSFER).
                if (!_mission.WeldSingleBlockPos.HasValue)
                {
                    var (curBlkPos, _) = nextBlock.Value;
                    _mission.WeldSingleBlockPos = targetGrid.WorldToGridInteger(curBlkPos);
                    Dbg($"[weld] Bloque actual fijado: {_mission.WeldSingleBlockPos.Value}");
                }

                var droneInv = GetInventoryAggregate(droneGrid);
                var connectedConn = GetConstructBlocks(droneGrid).OfType<IMyShipConnector>()
                    .FirstOrDefault(c => c.Status == MyShipConnectorStatus.Connected);
                var baseInv = connectedConn?.OtherConnector?.CubeGrid is MyCubeGrid baseGrid
                    ? BuildInventoryAggregate(baseGrid)
                    : null;
                var shortage = new List<string>();
                foreach (var kv in missingDict)
                {
                    double haveShip = droneInv.TryGetValue($"MyObjectBuilder_Component/{kv.Key}", out var entry) ? entry.TotalAmount : 0;
                    double haveBase = baseInv != null && baseInv.TryGetValue($"MyObjectBuilder_Component/{kv.Key}", out var bEntry) ? bEntry.TotalAmount : 0;
                    if (haveShip < kv.Value)
                    {
                        if (haveBase >= kv.Value)
                            shortage.Add($"{kv.Key} (ship: {haveShip:0}, base docked: {haveBase:0}, need {kv.Value}) -> TRANSFER from base");
                        else
                            shortage.Add($"{kv.Key} (ship: {haveShip:0}, base: {haveBase:0}, need {kv.Value}) -> need PRODUCE");
                    }
                }

                if (shortage.Count > 0)
                {
                    bool canRestockFromBase = missingDict.Any(kv =>
                    {
                        double haveShip = droneInv.TryGetValue($"MyObjectBuilder_Component/{kv.Key}", out var entry) ? entry.TotalAmount : 0;
                        if (haveShip >= kv.Value) return false;
                        double haveBase = baseInv != null && baseInv.TryGetValue($"MyObjectBuilder_Component/{kv.Key}", out var bEntry) ? bEntry.TotalAmount : 0;
                        return haveBase > 0;
                    });

                    if (connectedConn != null && canRestockFromBase)
                    {
                        var baseG = connectedConn.OtherConnector.CubeGrid as MyCubeGrid;
                        int moved = PullComponentsFromBaseToDrone(baseG, droneGrid, missingDict);
                        if (moved == 0)
                        {
                            // Si no cupieron porque hay otros componentes ocupando espacio, vaciar a la base y reintentar
                            ExecuteTransferCargo(droneGrid, "to_base", "ALL", 1000);
                            moved = PullComponentsFromBaseToDrone(baseG, droneGrid, missingDict);
                        }
                        if (moved > 0)
                        {
                            _inventoryCache.Remove(droneGrid.EntityId);
                            Dbg($"[weld-restock] Recargados {moved} tipos de componentes desde base acoplada.");
                            return;
                        }
                    }

                    _mission.WaitingForWeld = false;
                    _mission.WaitingForApproach = false;
                    _currentAutoMode = "NONE";
                    StopNativeAi(droneGrid);

                    string currentCode = !string.IsNullOrEmpty(_mission.WeldTargetCode)
                        ? _mission.WeldTargetCode
                        : targetGrid.DisplayName;

                    var autoSteps = new List<string>();
                    if (connectedConn == null)
                        autoSteps.Add($"{{\"action\":\"DOCK\",\"target\":\"{targetGrid.DisplayName}\"}}");

                    foreach (var kv in missingDict)
                    {
                        double haveShip = droneInv.TryGetValue($"MyObjectBuilder_Component/{kv.Key}", out var entry) ? entry.TotalAmount : 0;
                        if (haveShip < kv.Value)
                        {
                            int reqCount = Math.Max(kv.Value * 4, 40);
                            autoSteps.Add($"{{\"action\":\"TRANSFER\",\"direction\":\"to_ship\",\"item\":\"{kv.Key}\",\"count\":{reqCount}}}");
                        }
                    }
                    autoSteps.Add($"{{\"action\":\"WELD_STEP\",\"target\":\"{currentCode}\"}}");

                    while (_mission.PendingStepJsons.Count > 0)
                        autoSteps.Add(_mission.PendingStepJsons.Dequeue());
                    foreach (var s in autoSteps)
                        _mission.PendingStepJsons.Enqueue(s);

                    Dbg($"[weld-restock] Ciclo automático de recarga ({autoSteps.Count} pasos) para '{currentCode}'");
                    string firstStep = _mission.PendingStepJsons.Dequeue();
                    ExecuteSinglePlanStep($"[{firstStep}]", droneGrid, out _);
                    return;
                }

                var (blkPos, approachNormal) = nextBlock.Value;
                var workPos = FindClearWorkPosition(droneGrid, targetGrid, blkPos, approachNormal, isWeld: true);

                var gravWork = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(workPos);
                var upWork = gravWork.LengthSquared() > 0.01 ? -VRageMath.Vector3D.Normalize(gravWork) : droneGrid.WorldMatrix.Up;

                bool targetChanged = _activeNativeFlight == null ||
                                     _activeNativeFlight.Mode != "WELD" ||
                                     !_activeNativeFlight.WorkBlockPos.HasValue ||
                                     VRageMath.Vector3D.DistanceSquared(_activeNativeFlight.WorkBlockPos.Value, blkPos) > 0.1;

                if (targetChanged)
                {
                    double moveDist = VRageMath.Vector3D.Distance(GetShipPos(droneGrid), workPos);
                    if (moveDist > 4.0)
                    {
                        // Si el siguiente bloque está a >4 m, subir primero 4.5 m para pasar por encima de muros/bloques
                        var hopPos = workPos + upWork * 4.5;
                        var finalWp = new[] { new Sandbox.ModAPI.Ingame.MyWaypointInfo("Soldando", workPos) };
                        SetNativeAiWaypoint(droneGrid, hopPos, "WeldHop", 10f, true, true, 0f, out _, customWaypoints: finalWp, flightModeTag: "WELD", targetGridId: targetGrid.EntityId);
                    }
                    else
                    {
                        SetNativeAiWaypoint(droneGrid, workPos, "Soldando", 8f, true, true, 0f, out _, flightModeTag: "WELD", targetGridId: targetGrid.EntityId);
                    }
                }

                if (_activeNativeFlight != null)
                {
                    _activeNativeFlight.FinalTargetPos = workPos;
                    _activeNativeFlight.WorkBlockPos = blkPos;
                    _activeNativeFlight.WorkTargetGridId = targetGrid.EntityId;
                    _activeNativeFlight.IsWeldWork = true;
                }
            }
        }

        private static VRageMath.Vector3D FindClearWorkPosition(
            MyCubeGrid droneGrid,
            MyCubeGrid targetGrid,
            VRageMath.Vector3D blkPos,
            VRageMath.Vector3D preferredNormal,
            bool isWeld)
        {
            double blockHalfSize = targetGrid.GridSizeEnum == VRage.Game.MyCubeSize.Large ? 1.25 : 0.25;
            var shipHalf = droneGrid.PositionComp.LocalAABB.HalfExtents;

            // Obtener la herramienta más cercana al bloque y su desplazamiento respecto al centro de la nave
            VRageMath.Vector3D shipCenter = droneGrid.PositionComp.WorldAABB.Center;
            VRageMath.Vector3D toolHead = shipCenter;

            if (isWeld)
            {
                var w = GetConstructBlocks(droneGrid).OfType<Sandbox.ModAPI.IMyShipWelder>()
                    .Where(x => x.IsFunctional)
                    .OrderBy(x => VRageMath.Vector3D.DistanceSquared(x.WorldMatrix.Translation, blkPos))
                    .FirstOrDefault();
                if (w != null)
                    toolHead = w.WorldMatrix.Translation + w.WorldMatrix.Forward * w.PositionComp.LocalAABB.HalfExtents.Z;
            }
            else
            {
                var g = GetConstructBlocks(droneGrid).OfType<Sandbox.ModAPI.IMyShipGrinder>()
                    .Where(x => x.IsFunctional)
                    .OrderBy(x => VRageMath.Vector3D.DistanceSquared(x.WorldMatrix.Translation, blkPos))
                    .FirstOrDefault();
                if (g != null)
                    toolHead = g.WorldMatrix.Translation + g.WorldMatrix.Forward * g.PositionComp.LocalAABB.HalfExtents.Z;
            }

            double toolForwardDist = Math.Max(1.0, VRageMath.Vector3D.Distance(shipCenter, toolHead));

            // Generar direcciones candidatas ordenadas: preferida primero, luego arriba y los 4 lados
            var grav = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(blkPos);
            var planetUp = grav.LengthSquared() > 0.01 ? -VRageMath.Vector3D.Normalize(grav) : targetGrid.WorldMatrix.Up;

            var candidateDirs = new List<VRageMath.Vector3D> { preferredNormal, planetUp };
            VRageMath.Vector3I[] ortho = {
                VRageMath.Vector3I.Up, VRageMath.Vector3I.Left, VRageMath.Vector3I.Right,
                VRageMath.Vector3I.Forward, VRageMath.Vector3I.Backward, VRageMath.Vector3I.Down
            };
            foreach (var d in ortho)
            {
                var wDir = VRageMath.Vector3D.TransformNormal((VRageMath.Vector3D)d, targetGrid.WorldMatrix);
                wDir.Normalize();
                if (!candidateDirs.Any(existing => VRageMath.Vector3D.Dot(existing, wDir) > 0.9))
                    candidateDirs.Add(wDir);
            }

            // Distancias de trabajo dentro del radio del soldador/amoladora (0.5m a 1.6m desde la cara del bloque)
            double[] standoffs = { 0.5, 1.0, 1.5 };

            // Comprueba en O(1) usando WorldToGridInteger si todo el volumen de la nave cabe libre de bloques
            bool IsHullClearAt(VRageMath.Vector3D candidateToolPos, VRageMath.Vector3D approachDir)
            {
                // Cuando la herramienta está en candidateToolPos apuntando a -approachDir,
                // el centro de la nave queda desplazado hacia atrás por toolForwardDist
                VRageMath.Vector3D estShipCenter = candidateToolPos + approachDir * toolForwardDist;

                VRageMath.Vector3D fwd = -approachDir;
                VRageMath.Vector3D right = VRageMath.Vector3D.Cross(fwd, planetUp);
                if (right.LengthSquared() < 0.01) right = droneGrid.WorldMatrix.Right;
                else right.Normalize();
                VRageMath.Vector3D up = VRageMath.Vector3D.Cross(right, fwd);

                // Margen extra de 0.35 m alrededor del casco para evitar roces
                double hx = shipHalf.X + 0.35;
                double hy = shipHalf.Y + 0.35;
                double hz = shipHalf.Z + 0.35;

                // Muestrear 27 puntos (centro, caras, aristas y las 8 esquinas del casco)
                for (int ix = -1; ix <= 1; ix++)
                {
                    for (int iy = -1; iy <= 1; iy++)
                    {
                        for (int iz = -1; iz <= 1; iz++)
                        {
                            VRageMath.Vector3D sampleWorld = estShipCenter
                                + right * (ix * hx)
                                + up    * (iy * hy)
                                + fwd   * (iz * hz);

                            VRageMath.Vector3I cell = targetGrid.WorldToGridInteger(sampleWorld);
                            if (targetGrid.GetCubeBlock(cell) != null)
                                return false;
                        }
                    }
                }
                return true;
            }

            foreach (double st in standoffs)
            {
                foreach (var dir in candidateDirs)
                {
                    var candidateToolPos = blkPos + dir * (blockHalfSize + st);
                    if (IsHullClearAt(candidateToolPos, dir))
                        return candidateToolPos;
                }
            }

            // Respaldo: si el bloque está en un hueco muy cerrado, elevarse por encima del alcance vertical
            return blkPos + planetUp * (blockHalfSize + 1.6);
        }

        private string BuildAgentEnvironmentContext(MyCubeGrid grid, string goal)
        {
            var sb = new StringBuilder();
            sb.AppendLine(BuildBlocksList(grid, goal));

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

            // Bloque en curso y pasos en cola para que el LLM sepa qué está haciendo
            if (_mission != null)
            {
                if (!string.IsNullOrEmpty(_mission.WeldTargetCode))
                    sb.AppendLine($"CurrentlySoldering: {_mission.WeldTargetCode}");
                if (_mission.PendingStepJsons.Count > 0)
                {
                    var pending = _mission.PendingStepJsons.Take(5).Select(p => GetAction(p) ?? "?").ToList();
                    sb.AppendLine($"PendingSteps ({_mission.PendingStepJsons.Count}): {string.Join(", ", pending)}");
                }
            }

            return sb.ToString().TrimEnd();
        }

        private string InspectWorkTarget(MyCubeGrid droneGrid, string targetQuery)
        {
            string rawTarget = (targetQuery ?? "").Trim();

            if (_weldTargetMap.TryGetValue(rawTarget, out var weldInfo))
            {
                var wGrid = MyEntities.GetEntityById(weldInfo.GridId) as MyCubeGrid;
                var slim = (wGrid != null && weldInfo.GridPos.HasValue) ? wGrid.GetCubeBlock(weldInfo.GridPos.Value) : null;
                var missing = new Dictionary<string, int>();
                slim?.GetMissingComponents(missing);
                string missStr = missing.Count > 0
                    ? string.Join(", ", missing.Select(kv => $"{kv.Key}:{kv.Value}"))
                    : (weldInfo.Missing != null && weldInfo.Missing.Count > 0
                        ? string.Join(", ", weldInfo.Missing.Select(kv => $"{kv.Key}:{kv.Value}"))
                        : "ninguno (listo o proyectado)");
                return $"InspectBlock {weldInfo.Code}: '{weldInfo.BlockLabel}' en '{weldInfo.GridName}', componentes faltantes=[{missStr}]";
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

       private (VRageMath.Vector3D pos, VRageMath.Vector3D normal)? FindNextGrindableBlock(
            MyCubeGrid droneGrid,
            MyCubeGrid targetGrid,
            VRageMath.Vector3I? previousTarget)
        {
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
