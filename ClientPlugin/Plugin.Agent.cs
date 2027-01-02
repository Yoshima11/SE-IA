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
            public bool WaitingForRecharge;
            public bool RechargeModesApplied;
            public string RechargeResumeStepJson;
            public DateTime RechargeStartedUtc = DateTime.MinValue;
            public DateTime LastRechargeLogUtc = DateTime.MinValue;
            public bool WaitingForMine;
            public string MinePhase;
            public string MineOreName;
            public string MineTargetLabel;
            public VRageMath.Vector3D MineEntryPos;
            public VRageMath.Vector3D MineNormal;
            public VRageMath.Vector3D ChamberAnchor;
            public VRageMath.Vector3D MineLastBreadcrumbPos;
            public double MineDepth;
            public double MineLastMassKg;
            public DateTime MineNoGainSinceUtc = DateTime.UtcNow;
            public readonly List<VRageMath.Vector3D> MineOreTargets = new();
            public readonly List<VRageMath.Vector3D> TunnelBreadcrumbs = new();
            public readonly List<VRageMath.Vector3D> ChamberBreadcrumbs = new();
            public bool MineNeedsRechargeAfterExfil;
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
            public DateTime LastWeldInvLogUtc = DateTime.MinValue;
            public VRageMath.Vector3I? LastWeldInvLogPos;
            public bool WeldFinalRescanDone;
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
        private readonly System.Collections.Concurrent.ConcurrentDictionary<long, ActiveMission> _missionsByGrid = new();
        private long _currentMissionGridId;

        private ActiveMission _mission
        {
            get
            {
                if (_currentMissionGridId != 0 && _missionsByGrid.TryGetValue(_currentMissionGridId, out var cur))
                    return cur;
                foreach (var kv in _missionsByGrid)
                    return kv.Value;
                return null;
            }
            set
            {
                if (value == null)
                {
                    if (_currentMissionGridId != 0)
                        _missionsByGrid.Remove(_currentMissionGridId);
                    _currentMissionGridId = 0;
                }
                else
                {
                    _missionsByGrid[value.TargetGridId] = value;
                    _currentMissionGridId = value.TargetGridId;
                }
            }
        }

        private DateTime _lastWeldInvLogUtc
        {
            get => _mission != null ? _mission.LastWeldInvLogUtc : DateTime.MinValue;
            set { if (_mission != null) _mission.LastWeldInvLogUtc = value; }
        }

        private VRageMath.Vector3I? _lastWeldInvLogPos
        {
            get => _mission?.LastWeldInvLogPos;
            set { if (_mission != null) _mission.LastWeldInvLogPos = value; }
        }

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
            long abortGid = _mission != null ? _mission.TargetGridId : _currentMissionGridId;
            if (abortGid != 0)
            {
                var grid = MyEntities.GetEntityById(abortGid) as MyCubeGrid;
                if (grid != null) StopNativeAi(grid);
                _missionsByGrid.Remove(abortGid);
                if (_currentMissionGridId == abortGid) _currentMissionGridId = 0;
            }
            if (_missionsByGrid.Count == 0)
            {
                _activeSequences.Clear();
                _currentAutoMode = "NONE";
            }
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
            if (_missionsByGrid.Count == 0) return;
            long savedMissionGridId = _currentMissionGridId;
            long savedFlightGridId = _currentFlightGridId;
            var ids = _missionsByGrid.Keys.ToList();
            for (int i = 0; i < ids.Count; i++)
            {
                long gid = ids[i];
                if (!_missionsByGrid.ContainsKey(gid)) continue;
                _currentMissionGridId = gid;
                _currentFlightGridId = gid;
                ProcessSingleActiveMission();
            }
            _currentMissionGridId = savedMissionGridId;
            _currentFlightGridId = savedFlightGridId;
        }

        private static void GetShipEnergyAndH2Pct(MyCubeGrid grid, out double? batPct, out double? h2Pct)
        {
            batPct = null;
            h2Pct = null;
            if (grid == null) return;
            double batCur = 0, batMax = 0, h2Cur = 0, h2Cap = 0;
            foreach (var b in GetConstructBlocks(grid))
            {
                if (b is Sandbox.ModAPI.IMyBatteryBlock bat && bat.IsFunctional)
                {
                    batCur += bat.CurrentStoredPower;
                    batMax += bat.MaxStoredPower;
                }
                else if (b is Sandbox.ModAPI.IMyGasTank tank && tank.IsFunctional)
                {
                    string sub = "";
                    try { sub = b.BlockDefinition.Id.SubtypeName ?? ""; } catch { }
                    if (sub.IndexOf("Hydrogen", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        h2Cap += tank.Capacity;
                        h2Cur += tank.Capacity * tank.FilledRatio;
                    }
                }
            }
            if (batMax > 0.0) batPct = (batCur / batMax) * 100.0;
            if (h2Cap > 0.0) h2Pct = (h2Cur / h2Cap) * 100.0;
        }

        private static void SetShipRechargeMode(MyCubeGrid grid, bool recharging)
        {
            if (grid == null) return;
            foreach (var b in GetConstructBlocks(grid))
            {
                if (b is Sandbox.ModAPI.IMyBatteryBlock bat && bat.IsFunctional)
                    bat.ChargeMode = recharging ? Sandbox.ModAPI.Ingame.ChargeMode.Recharge : Sandbox.ModAPI.Ingame.ChargeMode.Auto;
                else if (b is Sandbox.ModAPI.IMyGasTank tank && tank.IsFunctional)
                {
                    string sub = "";
                    try { sub = b.BlockDefinition.Id.SubtypeName ?? ""; } catch { }
                    if (sub.IndexOf("Hydrogen", StringComparison.OrdinalIgnoreCase) >= 0)
                        tank.Stockpile = recharging;
                }
            }
        }

        private bool TryStartAutoRecharge(MyCubeGrid droneGrid, string resumeStepJson, string workTag)
        {
            GetShipEnergyAndH2Pct(droneGrid, out double? batPct, out double? h2Pct);
            bool lowBat = batPct.HasValue && batPct.Value < 20.0;
            bool lowH2 = h2Pct.HasValue && h2Pct.Value < 20.0;
            if (!lowBat && !lowH2) return false;

            string reason = $"batería={(batPct.HasValue ? $"{batPct.Value:0}%" : "n/a")}, H2={(h2Pct.HasValue ? $"{h2Pct.Value:0}%" : "n/a")}";
            var dockedConn = GetConstructBlocks(droneGrid).OfType<Sandbox.ModAPI.IMyShipConnector>()
                .FirstOrDefault(c => c.Status == MyShipConnectorStatus.Connected);

            _mission.WaitingForWeld = false;
            _mission.WaitingForGrind = false;
            _mission.WaitingForApproach = false;
            _mission.WaitingForMine = false;
            _currentAutoMode = "NONE";
            StopNativeAi(droneGrid);

            if (dockedConn != null)
            {
                _mission.WaitingForRecharge = true;
                _mission.RechargeModesApplied = false;
                _mission.RechargeResumeStepJson = resumeStepJson;
                _mission.RechargeStartedUtc = DateTime.UtcNow;
                _mission.LastRechargeLogUtc = DateTime.MinValue;
                Dbg($"[recharge] {workTag} pausado en '{droneGrid.DisplayName}' por {reason}. Ya acoplado, iniciando recarga.");
                return true;
            }

            var conn = FindNearestDockableConnector(droneGrid, "", 1500.0);
            if (conn == null)
            {
                Dbg($"[recharge] {workTag} pausado por {reason}. No hay conector libre <1500m.");
                ScheduleAgentStep(droneGrid, $"{workTag} paused due to low resources ({reason}). No dockable connector found within 1500m to recharge.");
                return true;
            }

            _mission.WaitingForRecharge = true;
            _mission.RechargeModesApplied = false;
            _mission.RechargeResumeStepJson = resumeStepJson;
            _mission.RechargeStartedUtc = DateTime.UtcNow;
            _mission.LastRechargeLogUtc = DateTime.MinValue;
            Dbg($"[recharge] {workTag} pausado en '{droneGrid.DisplayName}' por {reason}. Volviendo a '{conn.Value.name}' para recargar.");
            ExecuteSinglePlanStep($"[{{\"action\":\"DOCK\",\"target\":\"{conn.Value.name}\"}}]", droneGrid, out _);
            return true;
        }

        private void ProcessSingleActiveMission()
        {
            if (_mission == null || _inferenceBusy || _mission.WaitingForPb) return;

            if (_mission.WaitingForRecharge)
            {
                var nowR = DateTime.UtcNow;
                if (nowR < _mission.NextWorkCheckUtc) return;
                _mission.NextWorkCheckUtc = nowR.AddSeconds(1.0);

                var rGrid = MyEntities.GetEntityById(_mission.TargetGridId) as MyCubeGrid;
                if (rGrid == null)
                {
                    _mission.WaitingForRecharge = false;
                    return;
                }

                var rConn = GetConstructBlocks(rGrid).OfType<Sandbox.ModAPI.IMyShipConnector>()
                    .FirstOrDefault(c => c.Status == MyShipConnectorStatus.Connected);
                if (rConn == null)
                {
                    // Si aún está volando hacia el conector de recarga, esperar en silencio.
                    if (_activeNativeFlight != null) return;
                    _mission.WaitingForRecharge = false;
                    SetShipRechargeMode(rGrid, false);
                    ScheduleAgentStep(rGrid, "Recharge docking did not complete; ship is not docked.");
                    return;
                }

                if (!_mission.RechargeModesApplied)
                {
                    SetShipRechargeMode(rGrid, true);
                    _mission.RechargeModesApplied = true;
                    _mission.RechargeStartedUtc = nowR;
                    ShowChat($"Recargando baterías/H2 en '{rGrid.DisplayName}' (acoplada a '{rConn.OtherConnector?.CubeGrid?.DisplayName ?? "base"}').");
                }

                GetShipEnergyAndH2Pct(rGrid, out double? batNow, out double? h2Now);
                bool batDone = !batNow.HasValue || batNow.Value >= 90.0;
                bool h2Done = !h2Now.HasValue || h2Now.Value >= 90.0;
                bool timedOut = (nowR - _mission.RechargeStartedUtc).TotalMinutes >= 10.0;

                if ((nowR - _mission.LastRechargeLogUtc).TotalSeconds >= 10.0)
                {
                    _mission.LastRechargeLogUtc = nowR;
                    Dbg($"[recharge] '{rGrid.DisplayName}' batería={(batNow.HasValue ? $"{batNow.Value:0}%" : "n/a")} H2={(h2Now.HasValue ? $"{h2Now.Value:0}%" : "n/a")}");
                }

                if ((batDone && h2Done) || timedOut)
                {
                    SetShipRechargeMode(rGrid, false);
                    string resumeJson = _mission.RechargeResumeStepJson;
                    _mission.WaitingForRecharge = false;
                    _mission.RechargeModesApplied = false;
                    _mission.RechargeResumeStepJson = null;
                    Dbg($"[recharge] Finalizado en '{rGrid.DisplayName}' ({(timedOut ? "timeout 10m" : "nivel >=90%")}). Retomando trabajo.");
                    if (!string.IsNullOrEmpty(resumeJson))
                        ExecuteSinglePlanStep($"[{resumeJson}]", rGrid, out _);
                }
                return;
            }

            if (_mission.WaitingForMine)
            {
                var nowM = DateTime.UtcNow;
                if (nowM < _mission.NextWorkCheckUtc) return;
                _mission.NextWorkCheckUtc = nowM.AddMilliseconds(400);

                var mGrid = MyEntities.GetEntityById(_mission.TargetGridId) as MyCubeGrid;
                if (mGrid == null)
                {
                    _mission.WaitingForMine = false;
                    AbortMission("SeAI: Nave minera no disponible.");
                    return;
                }

                var mPos = mGrid.PositionComp.WorldAABB.Center;
                double mCargoPct = GetCargoFillPct(mGrid);
                double mMassKg = mGrid.Physics?.Mass ?? 0.0;
                double mMaxSafeKg = GetMaxSafeLoadableMassKg(mGrid);
                bool mTooHeavy = mMaxSafeKg < double.MaxValue && mMassKg >= mMaxSafeKg;
                GetShipEnergyAndH2Pct(mGrid, out double? mBat, out double? mH2);
                double energyFloor = _mission.MineDepth > 40.0 ? 30.0 : 20.0;
                bool mLowEnergy = (mBat.HasValue && mBat.Value < energyFloor) || (mH2.HasValue && mH2.Value < energyFloor);

                if (_mission.MinePhase == "TRANSIT")
                {
                    if (VRageMath.Vector3D.Distance(mPos, _mission.MineEntryPos) <= 8.0)
                    {
                        _mission.TunnelBreadcrumbs.Clear();
                        _mission.ChamberBreadcrumbs.Clear();
                        _mission.TunnelBreadcrumbs.Add(_mission.MineEntryPos);
                        _mission.MineLastBreadcrumbPos = mPos;
                        _mission.MineLastMassKg = mMassKg;
                        _mission.MineNoGainSinceUtc = nowM;
                        SetShipDrills(mGrid, true);
                        if (VRageMath.Vector3D.Distance(_mission.MineEntryPos, _mission.ChamberAnchor) > 4.0)
                        {
                            _mission.MinePhase = "ACCESS_TUNNEL";
                            StartMineFlight(mGrid, _mission.ChamberAnchor, "MineTunnel", 0.9f);
                        }
                        else
                        {
                            _mission.MinePhase = "CHAMBER";
                        }
                        Dbg($"[mine] Entrada alcanzada. Fase={_mission.MinePhase} prof={_mission.MineDepth:0.0}m.");
                    }
                    else if (_activeNativeFlight == null)
                    {
                        SetNativeAiWaypoint(mGrid, _mission.MineEntryPos, "MineEntry", 20f, true, false, 0f, out _, flightModeTag: "NAVIGATE");
                    }
                    return;
                }

                if (_mission.MinePhase == "ACCESS_TUNNEL" || _mission.MinePhase == "CHAMBER")
                {
                    if (mMassKg > _mission.MineLastMassKg + 5.0)
                    {
                        _mission.MineLastMassKg = mMassKg;
                        _mission.MineNoGainSinceUtc = nowM;
                    }

                    if (VRageMath.Vector3D.Distance(mPos, _mission.MineLastBreadcrumbPos) >= 3.5)
                    {
                        if (_mission.MinePhase == "ACCESS_TUNNEL") _mission.TunnelBreadcrumbs.Add(mPos);
                        else _mission.ChamberBreadcrumbs.Add(mPos);
                        _mission.MineLastBreadcrumbPos = mPos;
                    }

                    if (mCargoPct >= 85.0 || mTooHeavy || mLowEnergy)
                    {
                        _mission.MineNeedsRechargeAfterExfil = mLowEnergy;
                        _mission.MinePhase = _mission.ChamberBreadcrumbs.Count > 0 ? "BACKOUT_CHAMBER" : "EXFIL_TUNNEL";
                        Dbg($"[mine] Retorno activado (carga={mCargoPct:0}%, peso={(mTooHeavy ? "MAX" : "ok")}, bat={(mBat.HasValue ? $"{mBat.Value:0}%" : "n/a")}, H2={(mH2.HasValue ? $"{mH2.Value:0}%" : "n/a")}) -> {_mission.MinePhase}.");
                        return;
                    }

                    if (_mission.MinePhase == "ACCESS_TUNNEL")
                    {
                        if (VRageMath.Vector3D.Distance(mPos, _mission.ChamberAnchor) <= 3.5)
                        {
                            _mission.MinePhase = "CHAMBER";
                            _mission.MineNoGainSinceUtc = nowM;
                            Dbg("[mine] Cámara de veta alcanzada. Iniciando barrido.");
                        }
                        else if (_activeNativeFlight == null)
                        {
                            StartMineFlight(mGrid, _mission.ChamberAnchor, "MineTunnel", 0.9f);
                        }
                        return;
                    }

                    // CHAMBER: limpiar puntos alcanzados o estancados y elegir el más cercano
                    _mission.MineOreTargets.RemoveAll(pt => VRageMath.Vector3D.Distance(mPos, pt) <= 4.0);
                    if ((nowM - _mission.MineNoGainSinceUtc).TotalSeconds >= 12.0 && _mission.MineOreTargets.Count > 0)
                    {
                        _mission.MineOreTargets.RemoveAt(0);
                        _mission.MineNoGainSinceUtc = nowM;
                        StopNativeAi(mGrid);
                        _activeNativeFlight = null;
                    }

                    if (_mission.MineOreTargets.Count == 0)
                    {
                        _mission.MineNeedsRechargeAfterExfil = false;
                        _mission.MinePhase = _mission.ChamberBreadcrumbs.Count > 0 ? "BACKOUT_CHAMBER" : "EXFIL_TUNNEL";
                        Dbg("[mine] Sin más puntos en la veta; iniciando salida segura.");
                        return;
                    }

                    var nextOrePt = _mission.MineOreTargets.OrderBy(pt => VRageMath.Vector3D.DistanceSquared(mPos, pt)).First();
                    _mission.MineOreTargets.Remove(nextOrePt);
                    _mission.MineOreTargets.Insert(0, nextOrePt);
                    if (_activeNativeFlight == null || VRageMath.Vector3D.Distance(_activeNativeFlight.FinalTargetPos, nextOrePt) > 1.5)
                        StartMineFlight(mGrid, nextOrePt, "MineOre", 0.8f);
                    return;
                }

                if (_mission.MinePhase == "BACKOUT_CHAMBER")
                {
                    SetShipDrills(mGrid, true);
                    if (_mission.ChamberBreadcrumbs.Count == 0)
                    {
                        _mission.MinePhase = "EXFIL_TUNNEL";
                        return;
                    }
                    var bc = _mission.ChamberBreadcrumbs[_mission.ChamberBreadcrumbs.Count - 1];
                    if (VRageMath.Vector3D.Distance(mPos, bc) <= 3.0)
                    {
                        _mission.ChamberBreadcrumbs.RemoveAt(_mission.ChamberBreadcrumbs.Count - 1);
                        return;
                    }
                    if (_activeNativeFlight == null || VRageMath.Vector3D.Distance(_activeNativeFlight.FinalTargetPos, bc) > 1.5)
                        StartMineFlight(mGrid, bc, "MineBackout", 1.6f);
                    return;
                }

                if (_mission.MinePhase == "EXFIL_TUNNEL")
                {
                    SetShipDrills(mGrid, true);
                    if (_mission.TunnelBreadcrumbs.Count == 0)
                    {
                        SetShipDrills(mGrid, false);
                        StopNativeAi(mGrid);
                        _mission.WaitingForMine = false;
                        _currentAutoMode = "NONE";

                        bool hasMoreOre = _mission.MineOreTargets.Count > 0;
                        if (hasMoreOre || _mission.MineNeedsRechargeAfterExfil)
                        {
                            var dockConn = FindNearestDockableConnector(mGrid, "", 1500.0);
                            if (dockConn != null)
                            {
                                var autoSteps = new List<string>
                                {
                                    $"{{\"action\":\"DOCK\",\"target\":\"{dockConn.Value.name}\"}}",
                                    "{\"action\":\"TRANSFER\",\"direction\":\"to_base\",\"item\":\"ALL\",\"count\":999999}"
                                };
                                if (hasMoreOre)
                                    autoSteps.Add($"{{\"action\":\"MINE_STEP\",\"target\":\"{_mission.MineTargetLabel}\",\"ore\":\"{_mission.MineOreName}\"}}");
                                while (_mission.PendingStepJsons.Count > 0)
                                    autoSteps.Add(_mission.PendingStepJsons.Dequeue());
                                foreach (var s in autoSteps)
                                    _mission.PendingStepJsons.Enqueue(s);
                                string first = _mission.PendingStepJsons.Dequeue();
                                Dbg($"[mine] Superficie alcanzada. Descargando en '{dockConn.Value.name}' y retomando={hasMoreOre}.");
                                ExecuteSinglePlanStep($"[{first}]", mGrid, out _);
                                return;
                            }
                            ScheduleAgentStep(mGrid, "MINE_STEP exited to surface, but no dockable connector was found within 1500m to unload.");
                            return;
                        }

                        ShowChat($"Minería completada en '{_mission.MineTargetLabel}'.");
                        return;
                    }
                    var tbc = _mission.TunnelBreadcrumbs[_mission.TunnelBreadcrumbs.Count - 1];
                    if (VRageMath.Vector3D.Distance(mPos, tbc) <= 3.5)
                    {
                        _mission.TunnelBreadcrumbs.RemoveAt(_mission.TunnelBreadcrumbs.Count - 1);
                        return;
                    }
                    if (_activeNativeFlight == null || VRageMath.Vector3D.Distance(_activeNativeFlight.FinalTargetPos, tbc) > 1.5)
                        StartMineFlight(mGrid, tbc, "MineExfil", 1.6f);
                    return;
                }
            }

            if (_mission.WaitingForGrind)
            {
                var now = DateTime.UtcNow;
                if (now < _mission.NextWorkCheckUtc) return;
                _mission.NextWorkCheckUtc = now.AddMilliseconds(350);

                var droneGrid = MyEntities.GetEntityById(_mission.TargetGridId) as MyCubeGrid;
                var targetGrid = MyEntities.GetEntityById(_mission.GrindTargetGridId) as MyCubeGrid;
                if (droneGrid == null || targetGrid == null)
                {
                    if (droneGrid != null) StopNativeAi(droneGrid);
                    AbortMission("SeAI: Estructura o nave no disponible. Operación detenida.");
                    return;
                }

                string grindResume = $"{{\"action\":\"GRIND_STEP\",\"target\":\"{targetGrid.DisplayName}\"}}";
                if (TryStartAutoRecharge(droneGrid, grindResume, "GRIND_STEP"))
                    return;

                double cargoPct = GetCargoFillPct(droneGrid);
                double curMassKg = droneGrid.Physics?.Mass ?? 0.0;
                double maxSafeKg = GetMaxSafeLoadableMassKg(droneGrid);
                bool tooHeavy = maxSafeKg < double.MaxValue && curMassKg >= maxSafeKg;

                if (cargoPct >= 88.0 || tooHeavy)
                {
                    _mission.WaitingForGrind = false;
                    _mission.WaitingForApproach = false;
                    _currentAutoMode = "NONE";
                    StopNativeAi(droneGrid);

                    string reasonTag = tooHeavy
                        ? $"límite de peso ({curMassKg:0} kg >= {maxSafeKg:0} kg / 85% empuje)"
                        : $"carga llena ({cargoPct:0}%)";

                    var conn = FindNearestDockableConnector(droneGrid, "", 1500.0);
                    if (conn != null && conn.Value.targetGridId == targetGrid.EntityId)
                    {
                        // Si el conector más cercano pertenece al mismo objetivo que se está amolando,
                        // buscar cualquier otro conector libre compatible de otra grilla cercana.
                        var myPosG = droneGrid.WorldMatrix.Translation;
                        conn = null;
                        double bestD = double.MaxValue;
                        foreach (var ent in Sandbox.Game.Entities.MyEntities.GetEntities())
                        {
                            if (!(ent is MyCubeGrid og) || og.EntityId == droneGrid.EntityId || og.EntityId == targetGrid.EntityId) continue;
                            if (MyCubeGridGroups.Static?.Mechanical?.GetGroup(droneGrid)?.Nodes.Any(n => n.NodeData == og) == true) continue;
                            foreach (var oc in og.GetFatBlocks<MyCubeBlock>().OfType<Sandbox.ModAPI.IMyShipConnector>())
                            {
                                if (!oc.IsWorking || oc.Status == MyShipConnectorStatus.Connected) continue;
                                double d = VRageMath.Vector3D.Distance(myPosG, oc.WorldMatrix.Translation);
                                if (d <= 1500.0 && d < bestD)
                                {
                                    bestD = d;
                                    string cn = string.IsNullOrEmpty(oc.CustomName) ? og.DisplayName : $"{og.DisplayName} - {oc.CustomName}";
                                    conn = (cn, og.EntityId, oc.WorldMatrix.Translation, oc.WorldMatrix.Forward, oc.WorldMatrix.Up);
                                }
                            }
                        }
                    }
                    if (conn != null && conn.Value.targetGridId != targetGrid.EntityId)
                    {
                        var autoSteps = new List<string>
                        {
                            $"{{\"action\":\"DOCK\",\"target\":\"{conn.Value.name}\"}}",
                            "{\"action\":\"TRANSFER\",\"direction\":\"to_base\",\"item\":\"ALL\",\"count\":999999}",
                            $"{{\"action\":\"GRIND_STEP\",\"target\":\"{targetGrid.DisplayName}\"}}"
                        };
                        while (_mission.PendingStepJsons.Count > 0)
                            autoSteps.Add(_mission.PendingStepJsons.Dequeue());
                        foreach (var s in autoSteps)
                            _mission.PendingStepJsons.Enqueue(s);

                        Dbg($"[grind-unload] Descarga automática por {reasonTag} -> conector '{conn.Value.name}'.");
                        string firstStep = _mission.PendingStepJsons.Dequeue();
                        ExecuteSinglePlanStep($"[{firstStep}]", droneGrid, out _);
                        return;
                    }

                    ScheduleAgentStep(droneGrid, $"GRIND_STEP paused due to {reasonTag}. No dockable base connector found within 1500m to unload.");
                    return;
                }

                VRageMath.Vector3I? lockGrindCell = _mission.GrindSingleBlockPos;
                if (!lockGrindCell.HasValue && _activeNativeFlight != null && _activeNativeFlight.Mode == "GRIND" && _activeNativeFlight.WorkBlockPos.HasValue)
                {
                    var activeGrindCell = targetGrid.WorldToGridInteger(_activeNativeFlight.WorkBlockPos.Value);
                    bool activeSkipped = _skippedWorkBlocks.TryGetValue(activeGrindCell, out var aSkipUntil) && DateTime.UtcNow < aSkipUntil;
                    var activeSlim = FindBlockAt(targetGrid, activeGrindCell);
                    if (!activeSkipped && activeSlim != null && !activeSlim.IsDestroyed)
                        lockGrindCell = activeGrindCell;
                }
                var nextBlock = FindNextGrindableBlock(droneGrid, targetGrid, lockGrindCell);
                if (nextBlock == null)
                {
                    _mission.WaitingForGrind = false;
                    _mission.WaitingForApproach = false;
                    _mission.GrindSingleBlockPos = null;
                    _mission.GrindTargetCode = "";
                    _currentAutoMode = "NONE";
                    StopNativeAi(droneGrid);
                    int grindSkippedCount = GetNavState(droneGrid.EntityId).SkippedWorkBlocks.Count(kv => kv.Value > DateTime.UtcNow);
                    if (grindSkippedCount > 0)
                    {
                        Dbg($"[grind] GRIND detenido: {grindSkippedCount} bloque(s) sin acceso seguro en '{targetGrid.DisplayName}'.");
                        ShowChat($"Amolado detenido en '{targetGrid.DisplayName}': {grindSkippedCount} bloque(s) sin acceso seguro.");
                        return;
                    }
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
                RouteToWorkBlock(droneGrid, targetGrid, blkPos, approachNormal, isWeld: false);
            }

            if (_mission.WaitingForWeld)
            {
                var now = DateTime.UtcNow;
                if (now < _mission.NextWorkCheckUtc) return;
                _mission.NextWorkCheckUtc = now.AddMilliseconds(350);

                var droneGrid = MyEntities.GetEntityById(_mission.TargetGridId) as MyCubeGrid;
                var targetGrid = MyEntities.GetEntityById(_mission.WeldTargetGridId) as MyCubeGrid;
                if (droneGrid == null || targetGrid == null)
                {
                    if (droneGrid != null) StopNativeAi(droneGrid);
                    AbortMission("SeAI: Estructura o nave no disponible. Operación detenida.");
                    return;
                }

                _inventoryCache.Remove(droneGrid.EntityId);
                string weldResumeTarget = !string.IsNullOrEmpty(_mission.WeldTargetCode) ? _mission.WeldTargetCode : targetGrid.DisplayName;
                string weldResume = $"{{\"action\":\"WELD_STEP\",\"target\":\"{weldResumeTarget}\"}}";
                if (TryStartAutoRecharge(droneGrid, weldResume, "WELD_STEP"))
                    return;

                var nextBlock = FindNextWeldableBlock(droneGrid, targetGrid, out var missingDict, _mission.WeldSingleBlockPos);
                if (nextBlock == null && _mission.WeldSingleBlockPos.HasValue)
                {
                    var prevPos = _mission.WeldSingleBlockPos.Value;
                    _mission.WeldSingleBlockPos = null;
                    nextBlock = FindNextWeldableBlock(droneGrid, targetGrid, out missingDict, null);
                    if (nextBlock != null)
                    {
                        _mission.WeldFinalRescanDone = false;
                        Dbg($"[weld] Bloque {prevPos} completado/no disponible. Re-buscando siguiente bloque soldable en '{targetGrid.DisplayName}'.");
                    }
                }
                if (nextBlock == null)
                {
                    string finishedLabel = !string.IsNullOrEmpty(_mission.WeldTargetCode)
                        ? $"Target {_mission.WeldTargetCode} on '{targetGrid.DisplayName}'"
                        : $"All accessible blocks on '{targetGrid.DisplayName}'";
                    string prevWeldCode = _mission.WeldTargetCode;
                    _mission.WeldSingleBlockPos = null;
                    _mission.WeldTargetCode = "";
                    if (_mission.PendingStepJsons.Count > 0)
                    {
                        string peekNext = _mission.PendingStepJsons.Peek() ?? "";
                        bool nextIsWeld = peekNext.IndexOf("\"WELD_STEP\"", StringComparison.OrdinalIgnoreCase) >= 0;
                        string next = _mission.PendingStepJsons.Dequeue();
                        if (!nextIsWeld)
                        {
                            _mission.WaitingForWeld = false;
                            _mission.WaitingForApproach = false;
                            _currentAutoMode = "NONE";
                            StopNativeAi(droneGrid);
                        }
                        Dbg($"[chain] WELD_STEP completed, desencolando: {next}");
                        ExecuteSinglePlanStep($"[{next}]", droneGrid, out _);
                        return;
                    }
                    int skippedCount = GetNavState(droneGrid.EntityId).SkippedWorkBlocks.Count(kv => kv.Value > DateTime.UtcNow);
                    if (skippedCount > 0 && !_mission.WeldFinalRescanDone)
                    {
                        _mission.WeldFinalRescanDone = true;
                        var rescanNav = GetNavState(droneGrid.EntityId);
                        rescanNav.SkippedWorkBlocks.Clear();
                        rescanNav.UnreachableFailCount.Clear();
                        _mission.WeldSingleBlockPos = null;
                        Dbg($"[weld] Re-escaneando {skippedCount} bloque(s) omitido(s) en '{targetGrid.DisplayName}' antes de finalizar.");
                        return;
                    }
                    _mission.WaitingForWeld = false;
                    _mission.WaitingForApproach = false;
                    _currentAutoMode = "NONE";
                    StopNativeAi(droneGrid);
                    if (skippedCount > 0)
                    {
                        Dbg($"[weld] Detenido: {skippedCount} bloque(s) sin acceso seguro para la nave (no_clear_goal_pose) en '{targetGrid.DisplayName}'.");
                        ShowChat($"Soldadura detenida en '{targetGrid.DisplayName}': {skippedCount} bloque(s) sin acceso seguro.");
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

                _inventoryCache.Remove(droneGrid.EntityId);
                var droneInv = GetInventoryAggregate(droneGrid);
                var usableStock = GetWelderUsableStock(droneGrid);
                var connectedConn = GetConstructBlocks(droneGrid).OfType<IMyShipConnector>()
                    .FirstOrDefault(c => c.Status == MyShipConnectorStatus.Connected);
                var baseInv = connectedConn?.OtherConnector?.CubeGrid is MyCubeGrid baseGrid
                    ? BuildInventoryAggregate(baseGrid)
                    : null;
                var shortage = new List<string>();
                foreach (var kv in missingDict)
                {
                    double haveUsable = usableStock.TryGetValue(kv.Key, out double us) ? us : 0;
                    double haveBase = baseInv != null && baseInv.TryGetValue($"MyObjectBuilder_Component/{kv.Key}", out var bEntry) ? bEntry.TotalAmount : 0;
                    if (haveUsable < kv.Value)
                    {
                        if (haveBase >= kv.Value)
                            shortage.Add($"{kv.Key} (welder+cargo: {haveUsable:0}, base docked: {haveBase:0}, need {kv.Value}) -> TRANSFER from base");
                        else
                            shortage.Add($"{kv.Key} (welder+cargo: {haveUsable:0}, base: {haveBase:0}, need {kv.Value}) -> need PRODUCE");
                    }
                }

                if (shortage.Count > 0)
                {
                    var batchMissing = ComputeBatchMissingForWeld(targetGrid, missingDict, maxBlocks: 12);
                    bool canRestockFromBase = missingDict.Any(kv =>
                    {
                        double haveUsable = usableStock.TryGetValue(kv.Key, out double us) ? us : 0;
                        if (haveUsable >= kv.Value) return false;
                        double haveBase = baseInv != null && baseInv.TryGetValue($"MyObjectBuilder_Component/{kv.Key}", out var bEntry) ? bEntry.TotalAmount : 0;
                        return haveBase > 0;
                    });

                    if (connectedConn != null && canRestockFromBase)
                    {
                        var baseG = connectedConn.OtherConnector.CubeGrid as MyCubeGrid;
                        // PullComponentsFromBaseToDrone respeta el límite de peso seguro (85% del empuje vertical)
                        int moved = PullComponentsFromBaseToDrone(baseG, droneGrid, batchMissing);
                        if (moved == 0)
                        {
                            ExecuteTransferCargo(droneGrid, "to_base", "ALL", 999999);
                            moved = PullComponentsFromBaseToDrone(baseG, droneGrid, batchMissing);
                        }
                        if (moved > 0)
                        {
                            _inventoryCache.Remove(droneGrid.EntityId);
                            Dbg($"[weld-restock] Recargados {moved} tipos de componentes por lote (sin sobrepeso) desde base acoplada.");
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

                    if (connectedConn != null && !canRestockFromBase)
                    {
                        string missingMsg = string.Join("; ", shortage);
                        Dbg($"[weld-restock] Pausado: acoplado pero sin stock en base ({missingMsg}).");
                        ScheduleAgentStep(droneGrid, $"WELD_STEP paused: insufficient materials on ship and docked base ({missingMsg}).");
                        return;
                    }

                    var autoSteps = new List<string>();
                    if (connectedConn == null)
                    {
                        var restockConn = FindNearestDockableConnector(droneGrid, targetGrid.DisplayName, 1500.0)
                                          ?? FindNearestDockableConnector(droneGrid, "", 1500.0);
                        if (restockConn == null)
                        {
                            string missingMsg = string.Join("; ", shortage);
                            Dbg($"[weld-restock] Pausado: sin conector libre <1500m para recargar ({missingMsg}).");
                            ScheduleAgentStep(droneGrid, $"WELD_STEP paused: missing materials ({missingMsg}) and no dockable connector found within 1500m.");
                            return;
                        }
                        autoSteps.Add($"{{\"action\":\"DOCK\",\"target\":\"{restockConn.Value.name}\"}}");
                    }

                    var primaryNeed = batchMissing
                        .Where(kv => (usableStock.TryGetValue(kv.Key, out double us) ? us : 0) < kv.Value)
                        .OrderByDescending(kv => kv.Value - (usableStock.TryGetValue(kv.Key, out double us) ? us : 0))
                        .FirstOrDefault();
                    if (!string.IsNullOrEmpty(primaryNeed.Key))
                    {
                        double havePrimary = usableStock.TryGetValue(primaryNeed.Key, out double usP) ? usP : 0;
                        int reqPrimary = Math.Max(primaryNeed.Value - (int)Math.Floor(havePrimary), 50);
                        autoSteps.Add($"{{\"action\":\"TRANSFER\",\"direction\":\"to_ship\",\"item\":\"{primaryNeed.Key}\",\"count\":{reqPrimary}}}");
                    }
                    autoSteps.Add($"{{\"action\":\"WELD_STEP\",\"target\":\"{currentCode}\"}}");

                    while (_mission.PendingStepJsons.Count > 0)
                        autoSteps.Add(_mission.PendingStepJsons.Dequeue());
                    foreach (var s in autoSteps)
                        _mission.PendingStepJsons.Enqueue(s);

                    Dbg($"[weld-restock] Ciclo automático de recarga ({autoSteps.Count} pasos) para '{currentCode}' — falta: {string.Join("; ", shortage)}");
                    string firstStep = _mission.PendingStepJsons.Dequeue();
                    ExecuteSinglePlanStep($"[{firstStep}]", droneGrid, out _);
                    return;
                }

                if (_lastWeldInvLogPos != _mission.WeldSingleBlockPos || (DateTime.UtcNow - _lastWeldInvLogUtc).TotalSeconds > 5.0)
                {
                    _lastWeldInvLogPos = _mission.WeldSingleBlockPos;
                    _lastWeldInvLogUtc = DateTime.UtcNow;
                    string missTxt = missingDict.Count == 0
                        ? "VACIO"
                        : string.Join(", ", missingDict.Select(kv =>
                        {
                            double have = droneInv.TryGetValue($"MyObjectBuilder_Component/{kv.Key}", out var e) ? e.TotalAmount : 0;
                            return $"{kv.Key}:need={kv.Value}/have={have:0}";
                        }));
                    Dbg($"[weld-inv] cell={_mission.WeldSingleBlockPos} [{missTxt}]");
                    // DIAG conveyor: stock en welder (own) vs cargo
                    try
                    {
                        double welderOwn = 0, cargoStock = 0;
                        foreach (var cb in GetConstructBlocks(droneGrid))
                        {
                            if (!cb.HasInventory) continue;
                            var inv0 = cb.GetInventory(0) as VRage.Game.ModAPI.IMyInventory;
                            if (inv0 == null) continue;
                            bool isWelder2 = cb is Sandbox.ModAPI.IMyShipWelder;
                            bool isCargo2 = cb is Sandbox.ModAPI.IMyCargoContainer;
                            if (!isWelder2 && !isCargo2) continue;
                            for (int ii = 0; ii < inv0.ItemCount; ii++)
                            {
                                var it2 = inv0.GetItemAt(ii);
                                if (it2 == null) continue;
                                string sub2 = it2.Value.Type.SubtypeId;
                                bool matches2 = missingDict.Count == 0 || missingDict.ContainsKey(sub2);
                                if (!matches2) continue;
                                if (isWelder2) welderOwn += (double)it2.Value.Amount;
                                else cargoStock += (double)it2.Value.Amount;
                            }
                        }
                        if (welderOwn < 1.0 && cargoStock > 0.0)
                            Dbg($"[weld-inv] CONVEYOR?: welder own=0, cargo={cargoStock:0} — posible desconexión de conveyor");
                    }
                    catch { }
                }
                var (blkPos, approachNormal) = nextBlock.Value;
                RouteToWorkBlock(droneGrid, targetGrid, blkPos, approachNormal, isWeld: true);
            }
        }

        private static VRageMath.Vector3D FindClearWorkPosition(
            MyCubeGrid droneGrid,
            MyCubeGrid targetGrid,
            VRageMath.Vector3D blkPos,
            VRageMath.Vector3D preferredNormal,
            bool isWeld)
        {
            return FindClearWorkPosition(droneGrid, targetGrid, blkPos, preferredNormal, isWeld, out _);
        }

        private static VRageMath.Vector3D FindClearWorkPosition(
            MyCubeGrid droneGrid,
            MyCubeGrid targetGrid,
            VRageMath.Vector3D blkPos,
            VRageMath.Vector3D preferredNormal,
            bool isWeld,
            out VRageMath.Vector3D chosenNormal)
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

            // Distancias de trabajo dentro del radio del soldador/amoladora (1.2m a 2.5m desde la cara del bloque)
            double[] standoffs = { 1.2, 1.8, 2.5 };
            var planet = Sandbox.Game.Entities.MyGamePruningStructure.GetClosestPlanet(blkPos);
            bool checkPlanetGround = planet != null && grav.LengthSquared() > 0.01;

            // Límite de cabeceo real según sustentación disponible (propulsores hacia planetUp vs peso)
            double maxSinTilt = 0.62;
            if (grav.LengthSquared() > 0.01)
            {
                double massKg = Math.Max(500.0, droneGrid.Physics?.Mass ?? 1000.0);
                double maxUpThrust = 0.0;
                foreach (var t in GetConstructBlocks(droneGrid).OfType<Sandbox.ModAPI.IMyThrust>().Where(t => t.IsFunctional && t.MaxEffectiveThrust > 1.0f))
                {
                    double align = VRageMath.Vector3D.Dot(t.WorldMatrix.Backward, planetUp);
                    if (align > 0.0) maxUpThrust += t.MaxEffectiveThrust * align;
                }
                double weightN = massKg * grav.Length();
                double minCos = VRageMath.MathHelper.Clamp((weightN * 1.15) / Math.Max(1.0, maxUpThrust), 0.78, 1.0);
                maxSinTilt = Math.Sqrt(Math.Max(0.0, 1.0 - minCos * minCos));
            }

            // Recolectar todas las grillas cercanas para no chocar contra otras estructuras
            var checkSphere = new VRageMath.BoundingSphereD(blkPos, Math.Max(20.0, shipHalf.Length() + toolForwardDist + 10.0));
            var nearbyEntities = new List<VRage.Game.Entity.MyEntity>();
            Sandbox.Game.Entities.MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref checkSphere, nearbyEntities);
            var nearbyGrids = nearbyEntities.OfType<MyCubeGrid>().Where(g => g != droneGrid).ToList();
            if (!nearbyGrids.Contains(targetGrid)) nearbyGrids.Add(targetGrid);

            // Comprueba contra todas las grillas cercanas y el suelo planetario si el casco cabe libre
            bool IsHullClearAt(VRageMath.Vector3D candidateToolPos, VRageMath.Vector3D approachDir)
            {
                // Cuando la herramienta está en candidateToolPos apuntando a -approachDir,
                // el centro de la nave queda desplazado hacia atrás por toolForwardDist
                VRageMath.Vector3D estShipCenter = candidateToolPos + approachDir * toolForwardDist;

                VRageMath.Vector3D fwd = -approachDir;
                if (grav.LengthSquared() > 0.01)
                {
                    double vertComp = VRageMath.Vector3D.Dot(fwd, planetUp);
                    VRageMath.Vector3D horizComp = fwd - planetUp * vertComp;
                    if (horizComp.LengthSquared() > 0.001)
                    {
                        horizComp.Normalize();
                        double clampedVert = VRageMath.MathHelper.Clamp(vertComp, -maxSinTilt, maxSinTilt);
                        double horizScale = Math.Sqrt(Math.Max(0.0, 1.0 - clampedVert * clampedVert));
                        fwd = VRageMath.Vector3D.Normalize(horizComp * horizScale + planetUp * clampedVert);
                    }
                }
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

                            foreach (var ng in nearbyGrids)
                            {
                                VRageMath.Vector3I cell = ng.WorldToGridInteger(sampleWorld);
                                if (ng.GetCubeBlock(cell) != null)
                                    return false;
                            }
                            if (checkPlanetGround)
                            {
                                var probe = sampleWorld;
                                var surf = planet.GetClosestSurfacePointGlobal(ref probe);
                                if (VRageMath.Vector3D.Dot(sampleWorld - surf, planetUp) < 0.35)
                                    return false;
                            }
                        }
                    }
                }
                return true;
            }

            chosenNormal = planetUp;
            foreach (double st in standoffs)
            {
                foreach (var dir in candidateDirs)
                {
                    var candidateToolPos = blkPos + dir * (blockHalfSize + st);
                    if (IsHullClearAt(candidateToolPos, dir))
                    {
                        chosenNormal = dir;
                        return candidateToolPos;
                    }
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

        private static Dictionary<string, double> GetWelderUsableStock(MyCubeGrid droneGrid)
        {
            var stock = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            if (droneGrid == null) return stock;
            foreach (var b in GetConstructBlocks(droneGrid))
            {
                if (!b.HasInventory) continue;
                bool isWelder = b is Sandbox.ModAPI.IMyShipWelder;
                bool isCargo = b is Sandbox.ModAPI.IMyCargoContainer;
                // Ignorar cabinas/asientos/personaje: el soldador no puede soldar desde el inventario del piloto.
                if (!isWelder && !isCargo) continue;
                for (int invIdx = 0; invIdx < b.InventoryCount; invIdx++)
                {
                    var inv = b.GetInventory(invIdx) as VRage.Game.ModAPI.IMyInventory;
                    if (inv == null) continue;
                    for (int i = 0; i < inv.ItemCount; i++)
                    {
                        var it = inv.GetItemAt(i);
                        if (it == null) continue;
                        string sub = it.Value.Type.SubtypeId;
                        if (stock.TryGetValue(sub, out double cur))
                            stock[sub] = cur + (double)it.Value.Amount;
                        else
                            stock[sub] = (double)it.Value.Amount;
                    }
                }
            }
            return stock;
        }

        private static Dictionary<string, int> ComputeBatchMissingForWeld(MyCubeGrid targetGrid, Dictionary<string, int> currentBlockMissing, int maxBlocks = 12)
        {
            var batch = new Dictionary<string, int>(currentBlockMissing, StringComparer.OrdinalIgnoreCase);
            if (targetGrid == null) return batch;
            int counted = 0;
            var tmp = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (VRage.Game.ModAPI.IMySlimBlock slim in targetGrid.GetBlocks())
            {
                if (slim.IsFullIntegrity) continue;
                tmp.Clear();
                slim.GetMissingComponents(tmp);
                foreach (var kv in tmp)
                {
                    if (batch.TryGetValue(kv.Key, out int cur))
                        batch[kv.Key] = cur + kv.Value;
                    else
                        batch[kv.Key] = kv.Value;
                }
                if (++counted >= maxBlocks) break;
            }
            return batch;
        }

        private static void SetShipDrills(MyCubeGrid grid, bool enabled)
        {
            if (grid == null) return;
            foreach (var d in GetConstructBlocks(grid).OfType<Sandbox.ModAPI.IMyShipDrill>().Where(x => x.IsFunctional))
                d.Enabled = enabled;
        }

        private void StartMineFlight(MyCubeGrid grid, VRageMath.Vector3D targetPos, string label, float speed)
        {
            SetNativeAiWaypoint(grid, targetPos, label, speed, true, true, 0f, out _, flightModeTag: "MINE");
            if (_activeNativeFlight != null)
                _activeNativeFlight.MaxCruiseSpeed = speed;
        }

        private static double GetCargoFillPct(MyCubeGrid grid)
        {
            // Medir SOLO contenedores de carga y amoladoras (no diluir el promedio con cabinas, reactores, conectores u O2/H2 vacíos).
            double cargoTotal = 0, cargoUsed = 0;
            double maxSinglePct = 0;
            foreach (var b in grid.GetFatBlocks<MyCubeBlock>().Where(b => b.HasInventory))
            {
                bool isCargo = b is Sandbox.ModAPI.IMyCargoContainer;
                bool isGrinder = b is Sandbox.ModAPI.IMyShipGrinder || b is Sandbox.ModAPI.IMyShipDrill;
                if (!isCargo && !isGrinder) continue;

                var inv = b.GetInventory(0);
                if (inv == null || (double)inv.MaxVolume <= 0.0) continue;

                double bTotal = (double)inv.MaxVolume;
                double bUsed = (double)inv.CurrentVolume;
                double bPct = (bUsed / bTotal) * 100.0;

                if (isCargo)
                {
                    cargoTotal += bTotal;
                    cargoUsed += bUsed;
                    if (bPct > maxSinglePct) maxSinglePct = bPct;
                }
                else if (isGrinder && bPct > maxSinglePct)
                {
                    maxSinglePct = bPct;
                }
            }

            double cargoAvgPct = cargoTotal > 0 ? (cargoUsed / cargoTotal) * 100.0 : 0.0;
            return Math.Max(cargoAvgPct, maxSinglePct);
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
            var grindersNow = GetConstructBlocks(droneGrid).OfType<Sandbox.ModAPI.IMyShipGrinder>().Where(g => g.IsFunctional).ToList();
            var refPos2 = grindersNow.Count > 0
                ? grindersNow.Select(g => g.WorldMatrix.Translation + g.WorldMatrix.Forward * g.PositionComp.LocalAABB.HalfExtents.Z)
                    .OrderBy(p => VRageMath.Vector3D.DistanceSquared(p, targetGrid.PositionComp.WorldAABB.Center))
                    .First()
                : shipPos2;
            VRage.Game.ModAPI.IMySlimBlock closest = null;
            double closestDist = double.MaxValue;

            foreach (var slim in targetGrid.GetBlocks())
            {
                if (slim == null || slim.IsDestroyed) continue;
                if (_skippedWorkBlocks.TryGetValue(slim.Position, out var gSkipUntil) && DateTime.UtcNow < gSkipUntil) continue;
                var wpos = targetGrid.GridIntegerToWorld(slim.Position);
                double d = VRageMath.Vector3D.Distance(refPos2, wpos);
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
