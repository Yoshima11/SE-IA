using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities;
using Sandbox.ModAPI;
using VRageMath;

namespace ClientPlugin
{
    public partial class Plugin
    {
        // === ARQUITECTURA UNIFICADA DE NAVEGACIÓN DE TRABAJO (WELD / GRIND / MINE) ===
        private enum WorkFsmState
        {
            Idle,
            SelectPose,
            Transit,
            Rotate,
            Insert,
            Work,
            Recover
        }

        private struct ToolGroupInfo
        {
            public bool Valid;
            public int Count;
            public Vector3D TipWorld;
            public Vector3D FwdWorld;
            public Vector3D ComWorld;
            public Vector3D ToolOffsetFromComLocal;
        }

        private readonly Dictionary<long, WorkFsmState> _workFsmStates = new();
        private readonly Dictionary<long, DateTime> _workFsmLastLogUtc = new();
        private readonly Dictionary<long, double> _workTurnSign = new();

        private Vector3D GetWorkShipComWorld(MyCubeGrid grid)
        {
            if (grid?.Physics != null)
                return grid.Physics.CenterOfMassWorld;
            return grid != null ? grid.WorldMatrix.Translation : Vector3D.Zero;
        }

        /// <summary>
        /// Agrupa las herramientas funcionales (soldadores o amoladoras) que comparten
        /// la dirección Forward dominante (mayor número de bloques) y calcula su centroide
        /// de punta en mundo y su offset rígido respecto al centro de masa (CoM).
        /// </summary>
        private ToolGroupInfo ComputeToolGroupInfo(MyCubeGrid droneGrid, List<MyCubeBlock> blocks, bool isWeld, Vector3D aimTarget)
        {
            var info = new ToolGroupInfo
            {
                Valid = false,
                Count = 0,
                ComWorld = GetWorkShipComWorld(droneGrid),
                FwdWorld = droneGrid != null ? droneGrid.WorldMatrix.Forward : Vector3D.Forward,
                TipWorld = GetWorkShipComWorld(droneGrid),
                ToolOffsetFromComLocal = Vector3D.Zero
            };
            if (droneGrid == null || blocks == null) return info;

            var toolTips = new List<(Vector3D tip, Vector3D fwd, double distSq)>();
            if (isWeld)
            {
                foreach (var w in blocks.OfType<IMyShipWelder>())
                {
                    if (!w.IsFunctional) continue;
                    Vector3D tip = w.WorldMatrix.Translation + w.WorldMatrix.Forward * w.PositionComp.LocalAABB.HalfExtents.Z;
                    toolTips.Add((tip, w.WorldMatrix.Forward, Vector3D.DistanceSquared(tip, aimTarget)));
                }
            }
            else
            {
                foreach (var g in blocks.OfType<IMyShipGrinder>())
                {
                    if (!g.IsFunctional) continue;
                    Vector3D tip = g.WorldMatrix.Translation + g.WorldMatrix.Forward * g.PositionComp.LocalAABB.HalfExtents.Z;
                    toolTips.Add((tip, g.WorldMatrix.Forward, Vector3D.DistanceSquared(tip, aimTarget)));
                }
            }

            if (toolTips.Count == 0) return info;

            var anchor = toolTips.OrderBy(t => t.distSq).First();
            Vector3D sumTip = Vector3D.Zero;
            Vector3D sumFwd = Vector3D.Zero;
            int cnt = 0;
            foreach (var t in toolTips)
            {
                if (Vector3D.Dot(t.fwd, anchor.fwd) > 0.90)
                {
                    sumTip += t.tip;
                    sumFwd += t.fwd;
                    cnt++;
                }
            }
            if (cnt == 0) return info;

            Vector3D avgTip = sumTip / cnt;
            Vector3D avgFwd = sumFwd.LengthSquared() > 0.001 ? Vector3D.Normalize(sumFwd) : anchor.fwd;
            MatrixD invShip = MatrixD.Invert(droneGrid.WorldMatrix);

            info.Valid = true;
            info.Count = cnt;
            info.TipWorld = avgTip;
            info.FwdWorld = avgFwd;
            info.ToolOffsetFromComLocal = Vector3D.TransformNormal(avgTip - info.ComWorld, invShip);
            return info;
        }

        /// <summary>
        /// Calcula la posición exacta del centro de masa (CoM) para que la punta del
        /// grupo de herramientas toque la cara objetivo entrando por entryDirNorm.
        /// </summary>
        private static Vector3D ComputeGoalComPos(
            Vector3D targetBlockWorld,
            Vector3D entryDirNorm,
            double contactDist,
            ToolGroupInfo tool,
            MatrixD goalOrientation)
        {
            Vector3D rotatedOffset = Vector3D.TransformNormal(tool.ToolOffsetFromComLocal, goalOrientation);
            return targetBlockWorld - entryDirNorm * contactDist - rotatedOffset;
        }

        /// <summary>
        /// Error de rotación desacoplado con histéresis de sentido de giro (_workTurnSign):
        /// - Cuando horizDot &lt;= 0.35, fija un sentido de yaw (+1 o -1) y lo mantiene hasta
        ///   cruzar horizDot &gt; 0.35. Esto elimina por completo la oscilación en ±180°
        ///   (horizDot = -0.98) donde Cross(curHoriz, wantHoriz) cambiaba de signo.
        /// - Cuando horizDot &gt; 0.35, libera el sentido y aplica el vector 3D completo + nivelado.
        /// </summary>
        private Vector3D ComputeDecoupledWorkRotError(
            long gridId,
            Vector3D curFwd,
            Vector3D wantFwd,
            Vector3D ctrlUp,
            Vector3D planetUp,
            bool hasGrav)
        {
            double curAlignDot = Vector3D.Dot(curFwd, wantFwd);
            if (!hasGrav)
            {
                if (curAlignDot <= 0.35)
                {
                    if (!_workTurnSign.TryGetValue(gridId, out double spSign))
                    {
                        double raw = Vector3D.Dot(Vector3D.Cross(curFwd, wantFwd), ctrlUp);
                        spSign = raw >= 0.0 ? 1.0 : -1.0;
                        _workTurnSign[gridId] = spSign;
                    }
                    return ctrlUp * (spSign * 1.2);
                }
                _workTurnSign.Remove(gridId);
                return Vector3D.Cross(curFwd, wantFwd);
            }

            Vector3D curHoriz = curFwd - planetUp * Vector3D.Dot(curFwd, planetUp);
            Vector3D wantHoriz = wantFwd - planetUp * Vector3D.Dot(wantFwd, planetUp);
            if (curHoriz.LengthSquared() <= 0.01 || wantHoriz.LengthSquared() <= 0.01)
                return curAlignDot < -0.98 ? Vector3D.Cross(curFwd, ctrlUp) : Vector3D.Cross(curFwd, wantFwd);

            curHoriz.Normalize();
            wantHoriz.Normalize();
            double horizDot = Vector3D.Dot(curHoriz, wantHoriz);
            if (horizDot <= 0.35)
            {
                if (!_workTurnSign.TryGetValue(gridId, out double turnSign))
                {
                    double rawYaw = Vector3D.Dot(Vector3D.Cross(curHoriz, wantHoriz), planetUp);
                    turnSign = rawYaw >= 0.0 ? 1.0 : -1.0;
                    _workTurnSign[gridId] = turnSign;
                }
                if (!_workFsmLastLogUtc.TryGetValue(gridId + 1, out var lastYawUtc) || (DateTime.UtcNow - lastYawUtc).TotalSeconds >= 2.0)
                {
                    _workFsmLastLogUtc[gridId + 1] = DateTime.UtcNow;
                    double rawYawNow = Vector3D.Dot(Vector3D.Cross(curHoriz, wantHoriz), planetUp);
                    Dbg($"[work-yaw] hDot={horizDot:0.00} sign={turnSign:0} rawYaw={rawYawNow:0.00} alignDot={curAlignDot:0.00}");
                }
                return planetUp * (turnSign * 1.5) + Vector3D.Cross(ctrlUp, planetUp) * 1.0;
            }

            _workTurnSign.Remove(gridId);
            Vector3D err = Vector3D.Cross(curFwd, wantFwd);
            Vector3D wantRight = Vector3D.Cross(wantFwd, planetUp);
            if (wantRight.LengthSquared() > 0.001)
            {
                wantRight.Normalize();
                Vector3D wantUp = Vector3D.Cross(wantRight, wantFwd);
                err += Vector3D.Cross(ctrlUp, wantUp) * 1.4;
            }
            return err;
        }

        // Sobrecarga compatible con llamadas previas (sin gridId)
        private Vector3D ComputeDecoupledWorkRotError(
            Vector3D curFwd,
            Vector3D wantFwd,
            Vector3D ctrlUp,
            Vector3D planetUp,
            bool hasGrav)
        {
            return ComputeDecoupledWorkRotError(_currentFlightGridId, curFwd, wantFwd, ctrlUp, planetUp, hasGrav);
        }

        private WorkFsmState GetWorkFsmState(long gridId)
        {
            return _workFsmStates.TryGetValue(gridId, out var st) ? st : WorkFsmState.Idle;
        }

        private void SetWorkFsmState(long gridId, WorkFsmState next, string detail = "")
        {
            bool changed = !_workFsmStates.TryGetValue(gridId, out var prev) || prev != next;
            _workFsmStates[gridId] = next;
            var now = DateTime.UtcNow;
            bool logDue = !_workFsmLastLogUtc.TryGetValue(gridId, out var lastUtc) || (now - lastUtc).TotalSeconds >= 2.5;
            if (changed || logDue)
            {
                _workFsmLastLogUtc[gridId] = now;
                string suffix = string.IsNullOrEmpty(detail) ? "" : $" ({detail})";
                if (changed)
                    Dbg($"[work-fsm] {prev} -> {next}{suffix}");
                else
                    Dbg($"[work-fsm] {next}{suffix}");
            }
        }
    }
}