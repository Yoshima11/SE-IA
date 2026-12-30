using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Sandbox.Game.Entities;
using Sandbox.ModAPI;
using Sandbox.ModAPI.Ingame;
using Sandbox.ModAPI.Interfaces;
using VRageMath;

namespace ClientPlugin
{
    public partial class Plugin
    {
        public enum AiRoleMode
        {
            Idle,
            CombatAttack,
            CombatDefend
        }

        private sealed class ActiveNativeFlight
        {
            public long GridId;
            public string GridName;
            public string Mode; // "NAVIGATE", "PATROL", "MOVE_REL", "LEVEL", "LAND", "DOCK_SERVO", "WORK_HOVER", "FOLLOW_ENTITY"
            public string Label;
            public Vector3D FinalTargetPos;
            public List<MyWaypointInfo> RouteQueue = new();
            public int RouteIndex;
            public bool LoopRoute;
            public float MaxCruiseSpeed = 100f;
            public DateTime StartedUtc;
            public long TargetGridId;
            public long TargetConnectorId;
            public int ServoStage; // DOCK_SERVO: 0=Orientar, 1=Centrar, 2=Inserción
            public Vector3D IntegralVelError;
            public bool IsWeldWork;
            public long WorkTargetGridId = 0;
            public double FollowDistance = 50.0;
            public double FollowAltitude = 15.0;
            public bool AllowCollision;
            public Vector3D? UndockRetreatPos;
            public Vector3D? AuthorizedContactPos;
            public double AuthorizedContactRadius = 3.0;
            public Vector3D? WorkBlockPos;
            public Vector3D? WorkInsertDir;
            public bool InWorkInsertPhase;
            public DateTime? StuckSinceUtc;
            public int UnstuckCount;
            public List<Vector3D> SafeBreadcrumbs = new();
        }

        private readonly Dictionary<long, ActiveNativeFlight> _activeFlights = new();
        private long _currentFlightGridId;

        private ActiveNativeFlight _activeNativeFlight
        {
            get
            {
                if (_currentFlightGridId != 0 && _activeFlights.TryGetValue(_currentFlightGridId, out var cur))
                    return cur;
                foreach (var kv in _activeFlights)
                    return kv.Value;
                return null;
            }
            set
            {
                if (value == null)
                {
                    if (_currentFlightGridId != 0)
                        _activeFlights.Remove(_currentFlightGridId);
                    _currentFlightGridId = 0;
                }
                else
                {
                    _activeFlights[value.GridId] = value;
                    _currentFlightGridId = value.GridId;
                }
            }
        }

        private readonly struct NativeAiCluster
        {
            public readonly Sandbox.ModAPI.IMyFlightMovementBlock Flight;
            public readonly Sandbox.ModAPI.IMyOffensiveCombatBlock Offensive;
            public readonly Sandbox.ModAPI.IMyDefensiveCombatBlock Defensive;

            public NativeAiCluster(List<MyCubeBlock> blocks)
            {
                Flight    = blocks.OfType<Sandbox.ModAPI.IMyFlightMovementBlock>().FirstOrDefault(b => b.IsFunctional);
                Offensive = blocks.OfType<Sandbox.ModAPI.IMyOffensiveCombatBlock>().FirstOrDefault(b => b.IsFunctional);
                Defensive = blocks.OfType<Sandbox.ModAPI.IMyDefensiveCombatBlock>().FirstOrDefault(b => b.IsFunctional);
            }
        }

        private void ConfigureAiClusterExclusivity(List<MyCubeBlock> blocks, AiRoleMode mode)
        {
            var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

            foreach (var rec in blocks.OfType<Sandbox.ModAPI.IMyPathRecorderBlock>())
            {
                if (rec.Components != null)
                {
                    foreach (var comp in rec.Components)
                        if (comp.GetType().Name.Contains("PathRecorder"))
                            comp.GetType().GetMethod("StopPlay", flags)?.Invoke(comp, null);
                }
                if (rec.GetProperty("ActivateBehavior") != null) rec.SetValueBool("ActivateBehavior", false);
                rec.Enabled = false;
            }

            foreach (var b in blocks.OfType<Sandbox.ModAPI.IMyBasicMissionBlock>())
            {
                if (b.GetProperty("ActivateBehavior") != null) b.SetValueBool("ActivateBehavior", false);
                b.Enabled = false;
            }

            foreach (var off in blocks.OfType<Sandbox.ModAPI.IMyOffensiveCombatBlock>())
            {
                if (off.GetProperty("ActivateBehavior") != null) off.SetValueBool("ActivateBehavior", false);
                off.Enabled = false;
            }

            foreach (var def in blocks.OfType<Sandbox.ModAPI.IMyDefensiveCombatBlock>())
            {
                if (def.GetProperty("ActivateBehavior") != null) def.SetValueBool("ActivateBehavior", false);
                def.Enabled = false;
            }

            if (mode == AiRoleMode.Idle)
            {
                foreach (var fl in blocks.OfType<Sandbox.ModAPI.IMyFlightMovementBlock>())
                {
                    if (fl.GetProperty("ActivateBehavior") != null) fl.SetValueBool("ActivateBehavior", false);
                    fl.Enabled = false;
                }
            }
        }

        private static void ReleaseManualFlightOverrides(List<MyCubeBlock> blocks, bool enableDampeners = true)
        {
            foreach (var g in blocks.OfType<Sandbox.ModAPI.IMyGyro>())
            {
                g.GyroOverride = false;
                g.Pitch = 0f; g.Yaw = 0f; g.Roll = 0f;
            }
            foreach (var t in blocks.OfType<Sandbox.ModAPI.IMyThrust>())
                t.ThrustOverride = 0f;
            if (enableDampeners)
            {
                foreach (var c in blocks.OfType<Sandbox.ModAPI.IMyShipController>().Where(c => c.IsFunctional))
                    c.DampenersOverride = true;
            }
        }

        private static bool ValidateBlocksForMode(List<MyCubeBlock> blocks, string mode, out string error)
        {
            error = "";
            if (blocks == null || blocks.Count == 0) { error = "La nave no tiene bloques"; return false; }

            var ctrl = blocks.OfType<Sandbox.ModAPI.IMyShipController>().FirstOrDefault(c => c.IsFunctional);
            if (ctrl == null)
            {
                error = "No hay cabina o control remoto operativo en la nave";
                return false;
            }

            if (!blocks.OfType<Sandbox.ModAPI.IMyGyro>().Any(g => g.IsFunctional))
            {
                error = "No hay giroscopios operativos en la nave. La nave no puede orientarse.";
                return false;
            }

            var thrusters = blocks.OfType<Sandbox.ModAPI.IMyThrust>().Where(t => t.IsFunctional).ToList();
            if (thrusters.Count == 0)
            {
                error = "No hay propulsores operativos en la nave. La nave no puede moverse.";
                return false;
            }

            if (!thrusters.Any(t => t.MaxEffectiveThrust > 0))
            {
                error = "Los propulsores no tienen empuje efectivo (sin energía, sin combustible, o bloqueados).";
                return false;
            }

            if ((mode == "NAVIGATE" || mode == "DOCK" || mode == "DOCK_SERVO" || mode == "LAND" || mode == "WELD" || mode == "GRIND") &&
                !blocks.OfType<Sandbox.ModAPI.IMyCameraBlock>().Any(c => c.IsWorking))
            {
                Dbg("[Validation] WARN: no hay cámaras funcionales. El LiDAR usará CastRay físico y muestreo planetario.");
            }

            return true;
        }

        private static void PrepareShipForFlight(List<MyCubeBlock> blocks)
        {
            foreach (var gear in blocks.OfType<SpaceEngineers.Game.ModAPI.Ingame.IMyLandingGear>())
            {
                if (gear.AutoLock) gear.AutoLock = false;
                if (gear.IsLocked) gear.Unlock();
            }
            foreach (var conn in blocks.OfType<Sandbox.ModAPI.IMyShipConnector>())
            {
                if (conn.Status == MyShipConnectorStatus.Connected)
                    conn.Disconnect();
            }
            foreach (var t in blocks.OfType<Sandbox.ModAPI.IMyThrust>().Where(t => t.IsFunctional))
            {
                if (!t.Enabled) t.Enabled = true;
            }
            foreach (var g in blocks.OfType<Sandbox.ModAPI.IMyGyro>().Where(g => g.IsFunctional))
            {
                if (!g.Enabled) g.Enabled = true;
            }
        }

        private static List<MyWaypointInfo> BuildSafePlanetPath(Vector3D startPos, Vector3D endPos, string finalLabel, double clearanceMeters)
        {
            var route = new List<MyWaypointInfo>();
            var grav = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(startPos);
            double dist = Vector3D.Distance(startPos, endPos);

            if (grav.LengthSquared() < 0.01 || dist <= 250.0)
            {
                route.Add(new MyWaypointInfo(finalLabel, endPos));
                return route;
            }

            var planet = MyGamePruningStructure.GetClosestPlanet(startPos);
            if (planet == null)
            {
                route.Add(new MyWaypointInfo(finalLabel, endPos));
                return route;
            }

            Vector3D planetCenter = planet.PositionComp.GetPosition();
            double skyRadius = planet.MaximumRadius + 2000.0;

            int samples = Math.Max(16, Math.Min(300, (int)(dist / 30.0)));
            double[] radii = new double[samples + 1];
            for (int i = 0; i <= samples; i++)
            {
                double t = (double)i / samples;
                Vector3D chord = Vector3D.Lerp(startPos, endPos, t);
                Vector3D radial = Vector3D.Normalize(chord - planetCenter);
                Vector3D skyPt = planetCenter + radial * skyRadius;
                Vector3D surfPt = planet.GetClosestSurfacePointGlobal(ref skyPt);
                radii[i] = Vector3D.Distance(planetCenter, surfPt);
            }

            int wpCount = Math.Max(2, Math.Min(12, (int)(dist / 300.0)));
            int lookRadius = Math.Max(4, samples / 15);

            for (int s = 1; s < wpCount; s++)
            {
                double t = (double)s / wpCount;
                int idx = (int)(t * samples);
                double maxR = 0;
                for (int j = Math.Max(0, idx - lookRadius); j <= Math.Min(samples, idx + lookRadius); j++)
                    if (radii[j] > maxR) maxR = radii[j];

                double safeR = Math.Max(maxR + 80.0, maxR + clearanceMeters);
                Vector3D chord = Vector3D.Lerp(startPos, endPos, t);
                Vector3D radial = Vector3D.Normalize(chord - planetCenter);
                route.Add(new MyWaypointInfo($"Nav_{s}", planetCenter + radial * safeR));
            }

            double endR = Vector3D.Distance(planetCenter, endPos);
            double cliffMaxR = endR;
            int cliffLookSamples = Math.Min(samples, Math.Max(5, (int)(450.0 / 30.0)));
            for (int j = Math.Max(0, samples - cliffLookSamples); j <= samples; j++)
            {
                if (radii[j] > cliffMaxR) cliffMaxR = radii[j];
            }

            if (cliffMaxR > endR + 15.0)
            {
                Vector3D endRadial = Vector3D.Normalize(endPos - planetCenter);
                double dropAltR = Math.Max(cliffMaxR + 80.0, cliffMaxR + clearanceMeters);
                route.Add(new MyWaypointInfo("DropEntry", planetCenter + endRadial * dropAltR));
            }
            route.Add(new MyWaypointInfo(finalLabel, endPos));
            return route;
        }

        // === 1. NAVEGACIÓN POR WAYPOINTS A 60 HZ ===
        private bool SetNativeAiWaypoint(
            MyCubeGrid grid,
            Vector3D worldTarget,
            string label,
            float speedLimit,
            bool collisionAvoidance,
            bool precisionMode,
            float minAltitude,
            out string error,
            bool loopPatrol = false,
            IEnumerable<MyWaypointInfo> customWaypoints = null,
            string flightModeTag = "NAVIGATE",
            long targetGridId = 0)
        {
            error = "";
            if (grid == null) { error = "Grilla no válida"; return false; }

            var blocks = GetConstructBlocks(grid).ToList();
            if (!ValidateBlocksForMode(blocks, flightModeTag, out error))
                return false;

            ConfigureAiClusterExclusivity(blocks, AiRoleMode.Idle);
            PrepareShipForFlight(blocks);

            if (!loopPatrol && flightModeTag == "NAVIGATE")
                TryAutoJumpToTarget(grid, blocks, worldTarget, label);

            float safeMinAlt = minAltitude > 0f ? minAltitude : 180f;
            float effectiveSpeed = speedLimit;
            List<MyWaypointInfo> waypointsToLoad;
            if (customWaypoints != null)
            {
                waypointsToLoad = new List<MyWaypointInfo> { new MyWaypointInfo(label, worldTarget) };
                waypointsToLoad.AddRange(customWaypoints);
            }
            else if (!loopPatrol && collisionAvoidance && !precisionMode)
            {
                Vector3D startCenter = grid.PositionComp.WorldAABB.Center;
                double localDist = Vector3D.Distance(startCenter, worldTarget);
                if (flightModeTag == "NAVIGATE" && localDist <= 120.0)
                {
                    if (TryPlanLocalPath3D(grid, worldTarget, label, out var localWps, out string localReason) && localWps != null && localWps.Count > 0)
                    {
                        waypointsToLoad = localWps;
                        effectiveSpeed = Math.Min(speedLimit, 8f);
                        Dbg($"[LocalNav] A* 3D ({localDist:0.0}m) -> {localReason}");
                    }
                    else
                    {
                        Dbg($"[LocalNav] Fallback ({localDist:0.0}m): {localReason}");
                        if (localReason != "open_no_obstacles")
                            effectiveSpeed = Math.Min(speedLimit, 12f);
                        waypointsToLoad = BuildSafePlanetPath(startCenter, worldTarget, label, safeMinAlt);
                    }
                }
                else
                {
                    waypointsToLoad = BuildSafePlanetPath(startCenter, worldTarget, label, safeMinAlt);
                }
            }
            else
            {
                waypointsToLoad = new List<MyWaypointInfo> { new MyWaypointInfo(label, worldTarget) };
            }

            _activeNativeFlight = new ActiveNativeFlight
            {
                GridId = grid.EntityId,
                GridName = grid.DisplayName,
                Mode = loopPatrol ? "PATROL" : flightModeTag,
                Label = label,
                FinalTargetPos = waypointsToLoad.Last().Coords,
                RouteQueue = waypointsToLoad,
                RouteIndex = 0,
                LoopRoute = loopPatrol,
                MaxCruiseSpeed = MathHelper.Clamp(effectiveSpeed, 2f, 100f),
                StartedUtc = DateTime.UtcNow,
                TargetGridId = targetGridId,
                IntegralVelError = Vector3D.Zero,
                AllowCollision = !collisionAvoidance
            };

            Dbg($"[Pilot60Hz] Ruta ({_activeNativeFlight.Mode}) -> '{label}' ({waypointsToLoad.Count} waypoints, maxSpd={effectiveSpeed:0}m/s)");
            return true;
        }

        // === 2. MANIOBRAS DE PRECISIÓN A 60 HZ (MOVE_REL / LAND / LEVEL / DOCK / WORK_HOVER) ===
        private bool StartPrecisionManeuver(
            MyCubeGrid grid,
            string mode,
            Vector3D targetPos,
            string label,
            out string error,
            long targetGridId = 0,
            long targetConnectorId = 0,
            bool isWeldWork = true)
        {
            error = "";
            if (grid == null) { error = "Grilla no válida"; return false; }

            var blocks = GetConstructBlocks(grid).ToList();
            if (!ValidateBlocksForMode(blocks, mode, out error))
                return false;

            var ctrl = blocks.OfType<Sandbox.ModAPI.IMyShipController>().First(c => c.IsFunctional);
            ConfigureAiClusterExclusivity(blocks, AiRoleMode.Idle);

            Vector3D? retreatPos = null;
            if (mode == "DOCK_SERVO")
            {
                var connectedOld = blocks.OfType<Sandbox.ModAPI.IMyShipConnector>()
                    .FirstOrDefault(c => c.Status == MyShipConnectorStatus.Connected);
                if (connectedOld != null)
                    retreatPos = ctrl.GetPosition() - (connectedOld.WorldMatrix.Forward * 8.0);
            }

            if (mode == "LAND")
            {
                foreach (var gear in blocks.OfType<SpaceEngineers.Game.ModAPI.Ingame.IMyLandingGear>().Where(g => g.IsFunctional))
                    gear.AutoLock = true;
            }
            else if (mode != "LEVEL")
            {
                PrepareShipForFlight(blocks);
            }

            _activeNativeFlight = new ActiveNativeFlight
            {
                GridId = grid.EntityId,
                GridName = grid.DisplayName,
                Mode = mode,
                Label = label,
                FinalTargetPos = targetPos,
                StartedUtc = DateTime.UtcNow,
                TargetGridId = targetGridId,
                TargetConnectorId = targetConnectorId,
                ServoStage = 0,
                IntegralVelError = Vector3D.Zero,
                IsWeldWork = isWeldWork,
                UndockRetreatPos = retreatPos
            };

            Dbg($"[Pilot60Hz] Iniciado modo '{mode}' -> '{label}'");
            return true;
        }

        // === 3. SEGUIMIENTO DE ENTIDADES A 60 HZ (FOLLOW) ===
        private bool StartFollowEntity(MyCubeGrid grid, long targetEntityId, string label, double distance, double altitude, out string error)
        {
            error = "";
            if (grid == null) { error = "Grilla no válida"; return false; }

            var targetEnt = MyEntities.GetEntityById(targetEntityId);
            if (targetEnt == null)
            {
                error = $"La entidad objetivo '{label}' no está disponible";
                return false;
            }

            var blocks = GetConstructBlocks(grid).ToList();
            if (!ValidateBlocksForMode(blocks, "FOLLOW_ENTITY", out error))
                return false;

            ConfigureAiClusterExclusivity(blocks, AiRoleMode.Idle);
            PrepareShipForFlight(blocks);

            _activeNativeFlight = new ActiveNativeFlight
            {
                GridId = grid.EntityId,
                GridName = grid.DisplayName,
                Mode = "FOLLOW_ENTITY",
                Label = label,
                TargetGridId = targetEntityId,
                FollowDistance = Math.Max(5.0, distance),
                FollowAltitude = Math.Max(5.0, altitude),
                StartedUtc = DateTime.UtcNow,
                IntegralVelError = Vector3D.Zero
            };

            Dbg($"[Pilot60Hz] FOLLOW_ENTITY -> '{label}' (id={targetEntityId}, dist={distance:0}m, alt={altitude:0}m)");
            return true;
        }

        private bool TryAutoJumpToTarget(MyCubeGrid grid, List<MyCubeBlock> blocks, Vector3D worldTarget, string label)
        {
            try
            {
                double dist = Vector3D.Distance(grid.WorldMatrix.Translation, worldTarget);
                if (dist < 5000.0) return false;

                var gravStart = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(grid.WorldMatrix.Translation);
                var gravEnd   = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(worldTarget);
                if (gravStart.Length() > 0.5f || gravEnd.Length() > 0.5f)
                    return false;

                var jumpDrive = blocks.OfType<Sandbox.ModAPI.IMyJumpDrive>()
                    .FirstOrDefault(jd => jd.IsWorking && jd.Status == Sandbox.ModAPI.Ingame.MyJumpDriveStatus.Ready);
                if (jumpDrive == null)
                    return false;

                var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                var jdType = jumpDrive.GetType();
                var targetProp = jdType.GetProperty("JumpTarget", flags);
                if (targetProp != null && targetProp.CanWrite)
                {
                    targetProp.SetValue(jumpDrive, (Vector3D?)worldTarget);
                }
                else
                {
                    var storedField = jdType.GetField("m_storedJumpTarget", flags) ?? jdType.GetField("m_jumpTarget", flags);
                    storedField?.SetValue(jumpDrive, (Vector3D?)worldTarget);
                }

                jumpDrive.Jump(false);
                var statusAfter = jumpDrive.Status;
                if (statusAfter == Sandbox.ModAPI.Ingame.MyJumpDriveStatus.Jumping ||
                    statusAfter == Sandbox.ModAPI.Ingame.MyJumpDriveStatus.Ready)
                {
                    Dbg($"[JumpDrive] Salto iniciado en '{grid.DisplayName}' hacia '{label}' ({dist / 1000.0:0.1} km)");
                    return true;
                }
                return false;
            }
            catch (Exception ex)
            {
                Dbg("[JumpDrive] No se pudo activar salto automático: " + ex.Message);
                return false;
            }
        }

        // === CAPA BASE 1: NIVELADO HORIZONTAL PERMANENTE (60 HZ) ===
        private static bool ApplyHorizonLeveling60Hz(
            MyCubeGrid grid,
            Sandbox.ModAPI.IMyShipController ctrl,
            List<MyCubeBlock> blocks,
            Vector3D grav,
            Vector3D? optionalYawForward = null)
        {
            bool hasGrav = grav.LengthSquared() > 0.01;
            if (!hasGrav && !optionalYawForward.HasValue) return true;

            Vector3D rotError = Vector3D.Zero;
            Vector3D planetUp = ctrl.WorldMatrix.Up;

            if (hasGrav)
            {
                planetUp = -Vector3D.Normalize(grav);
                rotError += Vector3D.Cross(ctrl.WorldMatrix.Up, planetUp) * 1.4;
            }

            if (optionalYawForward.HasValue && optionalYawForward.Value.LengthSquared() > 0.01)
            {
                Vector3D flatTargetFwd = optionalYawForward.Value - Vector3D.Dot(optionalYawForward.Value, planetUp) * planetUp;
                Vector3D flatShipFwd = ctrl.WorldMatrix.Forward - Vector3D.Dot(ctrl.WorldMatrix.Forward, planetUp) * planetUp;
                if (flatTargetFwd.LengthSquared() > 0.01 && flatShipFwd.LengthSquared() > 0.01)
                {
                    flatTargetFwd.Normalize();
                    flatShipFwd.Normalize();
                    rotError += Vector3D.Cross(flatShipFwd, flatTargetFwd) * 0.6;
                }
            }

            Vector3D angVel = grid.Physics != null ? (Vector3D)grid.Physics.AngularVelocity : Vector3D.Zero;
            Vector3D targetRot = (rotError * 3.2) - (angVel * 1.8);

            foreach (var g in blocks.OfType<Sandbox.ModAPI.IMyGyro>().Where(g => g.IsWorking))
            {
                g.GyroOverride = true;
                g.Pitch = (float)MathHelper.Clamp(Vector3D.Dot(targetRot, g.WorldMatrix.Left),    -1.2, 1.2);
                g.Yaw   = (float)MathHelper.Clamp(Vector3D.Dot(targetRot, g.WorldMatrix.Down),    -1.2, 1.2);
                g.Roll  = (float)MathHelper.Clamp(Vector3D.Dot(targetRot, g.WorldMatrix.Forward), -1.2, 1.2);
            }

            return (!hasGrav || Vector3D.Distance(ctrl.WorldMatrix.Up, planetUp) < 0.025) && angVel.Length() < 0.04;
        }

        private bool TryEscapeIfRotationStuck(
            MyCubeGrid grid,
            Sandbox.ModAPI.IMyShipController ctrl,
            List<MyCubeBlock> blocks,
            List<MyWaypointInfo> route,
            ActiveNativeFlight state,
            Vector3D shipPos,
            Vector3D currentFwd,
            Vector3D planetUp,
            double currentDot)
        {
            double angSpd = grid.Physics != null ? grid.Physics.AngularVelocity.Length() : 0.0;
            if (angSpd >= 0.04)
            {
                state.StuckSinceUtc = null;
                return false;
            }
            if (!state.StuckSinceUtc.HasValue)
            {
                state.StuckSinceUtc = DateTime.UtcNow;
                return false;
            }
            if ((DateTime.UtcNow - state.StuckSinceUtc.Value).TotalSeconds <= 0.85)
                return false;

            state.StuckSinceUtc = null;
            state.IntegralVelError = Vector3D.Zero;
            state.UnstuckCount++;
            if (state.UnstuckCount > 2)
                return false;

            Vector3D backDir = currentFwd.LengthSquared() > 0.01 ? -Vector3D.Normalize(currentFwd) : -ctrl.WorldMatrix.Forward;
            Vector3D sideDir = Vector3D.Cross(backDir, planetUp);
            if (sideDir.LengthSquared() < 0.01) sideDir = ctrl.WorldMatrix.Right;
            else sideDir.Normalize();

            var escCams = blocks.OfType<Sandbox.ModAPI.IMyCameraBlock>().Where(c => c.IsWorking).ToList();
            Vector3D[] escapeDirs = state.UnstuckCount == 1
                ? new[] { backDir, sideDir, -sideDir, planetUp, -planetUp }
                : new[] { sideDir, -sideDir, backDir, planetUp, -planetUp };

            Vector3D bestDir = backDir;
            double bestClear = -1.0;
            for (int ei = 0; ei < escapeDirs.Length; ei++)
            {
                Vector3D hitPt = CastLidarRay(grid, escCams, shipPos, escapeDirs[ei], 12.0, out _);
                double dRay = hitPt == Vector3D.Zero ? 12.0 : Vector3D.Distance(shipPos, hitPt);
                if (dRay > bestClear) { bestClear = dRay; bestDir = escapeDirs[ei]; }
                if (ei == 0 && dRay >= 3.0) break;
                if (dRay >= 10.0) break;
            }

            double escDist = MathHelper.Clamp(bestClear > 0 ? bestClear * 0.5 : 3.5, 2.5, 4.5);
            state.InWorkInsertPhase = false;
            route.Insert(state.RouteIndex, new MyWaypointInfo("UnstuckHop", shipPos + bestDir * escDist));
            Dbg($"[Pilot60Hz] Giro bloqueado (#{state.UnstuckCount}, mode={state.Mode}, dot={currentDot:0.00}, angVel={angSpd:0.00}): retrocediendo {escDist:0.0} m (libre={bestClear:0.0}m) para rotar.");
            return true;
        }

        private static Vector3D CastLidarRay(
            MyCubeGrid grid,
            List<Sandbox.ModAPI.IMyCameraBlock> cameras,
            Vector3D origin,
            Vector3D direction,
            double maxRange,
            out long hitEntityId)
        {
            hitEntityId = 0;
            if (direction.LengthSquared() < 0.001 || maxRange <= 0.5) return Vector3D.Zero;
            direction.Normalize();

            Sandbox.ModAPI.IMyCameraBlock bestCam = null;
            double bestDot = 0.71;

            foreach (var cam in cameras)
            {
                if (!cam.EnableRaycast) cam.EnableRaycast = true;
                double dot = Vector3D.Dot(cam.WorldMatrix.Forward, direction);
                if (dot > bestDot && cam.AvailableScanRange > 10.0)
                {
                    bestDot = dot;
                    bestCam = cam;
                }
            }

            if (bestCam != null)
            {
                try
                {
                    double effectiveRange = Math.Min(maxRange, bestCam.AvailableScanRange * 0.95);
                    Vector3D localDir = Vector3D.TransformNormal(direction, MatrixD.Transpose(bestCam.WorldMatrix));
                    float yawDeg = (float)MathHelper.ToDegrees(Math.Atan2(-localDir.X, -localDir.Z));
                    float pitchDeg = (float)MathHelper.ToDegrees(Math.Asin(MathHelper.Clamp(localDir.Y, -1.0, 1.0)));

                    if (Math.Abs(yawDeg) <= 45f && Math.Abs(pitchDeg) <= 45f && bestCam.CanScan(effectiveRange))
                    {
                        var info = bestCam.Raycast(effectiveRange, pitchDeg, yawDeg);
                        if (!info.IsEmpty() && info.HitPosition.HasValue && info.EntityId != grid.EntityId)
                        {
                            hitEntityId = info.EntityId;
                            return info.HitPosition.Value;
                        }
                    }
                }
                catch { }
            }

            try
            {
                var hits = new List<VRage.Game.ModAPI.IHitInfo>();
                Sandbox.ModAPI.MyAPIGateway.Physics?.CastRay(origin, origin + direction * maxRange, hits);
                foreach (var h in hits)
                {
                    if (h.HitEntity == null || h.HitEntity.EntityId == grid.EntityId) continue;
                    if (h.HitEntity is MyCubeGrid otherGrid &&
                        MyCubeGridGroups.Static?.Mechanical?.GetGroup(grid)?.Nodes.Any(n => n.NodeData == otherGrid) == true)
                        continue;

                    hitEntityId = h.HitEntity.EntityId;
                    return h.Position;
                }
            }
            catch { }

            return Vector3D.Zero;
        }

        private static double GetDirectionalBrakeAccel(
            List<MyCubeBlock> blocks,
            double massKg,
            Vector3D grav,
            Vector3D rayDirection)
        {
            if (rayDirection.LengthSquared() < 0.0001) return 5.0;
            Vector3D dir = Vector3D.Normalize(rayDirection);
            Vector3D stopThrustDir = -dir;

            double stopThrustN = 0.0;
            foreach (var t in blocks.OfType<Sandbox.ModAPI.IMyThrust>().Where(t => t.IsFunctional))
            {
                double align = Vector3D.Dot(t.WorldMatrix.Backward, stopThrustDir);
                if (align > 0.2)
                    stopThrustN += t.MaxEffectiveThrust * align;
            }

            double gravAssist = Vector3D.Dot(grav, stopThrustDir);
            double netAccel = (stopThrustN / Math.Max(500.0, massKg)) + gravAssist;
            return Math.Max(0.25, netAccel);
        }

        private static double DistanceFromShipHull(MyCubeGrid grid, Vector3D worldPoint)
        {
            Vector3D center = grid.PositionComp.WorldAABB.Center;
            Vector3D rel = worldPoint - center;
            var wm = grid.WorldMatrix;
            var half = grid.PositionComp.LocalAABB.HalfExtents;

            double dx = MathHelper.Clamp(Vector3D.Dot(rel, wm.Right),   -half.X, half.X);
            double dy = MathHelper.Clamp(Vector3D.Dot(rel, wm.Up),      -half.Y, half.Y);
            double dz = MathHelper.Clamp(Vector3D.Dot(rel, wm.Forward), -half.Z, half.Z);

            Vector3D closestOnHull = center + (wm.Right * dx) + (wm.Up * dy) + (wm.Forward * dz);
            return Vector3D.Distance(closestOnHull, worldPoint);
        }

        // === CAPA BASE 2: ÚNICO CONTROL DE COLISIONES POR LIDAR (60 HZ) ===
        private static Vector3D ComputeSafeVelocity60Hz(
            MyCubeGrid grid,
            Sandbox.ModAPI.IMyShipController ctrl,
            List<MyCubeBlock> blocks,
            Vector3D desiredVel,
            Vector3D grav,
            ActiveNativeFlight flightState)
        {
            if (flightState != null && flightState.AllowCollision)
                return desiredVel;

            string mode = flightState?.Mode ?? "";
            bool isPrecision = mode == "DOCK" || mode == "WELD" || mode == "GRIND" || mode == "LAND";
            Vector3D shipCenter = grid.PositionComp.WorldAABB.Center;
            Vector3D curVel = grid.Physics != null ? (Vector3D)grid.Physics.LinearVelocity : Vector3D.Zero;
            double refSpeed = Math.Max(curVel.Length(), desiredVel.Length());
            double mass = Math.Max(500.0, grid.Physics?.Mass ?? 1000.0);
            var half = grid.PositionComp.LocalAABB.HalfExtents;
            double shipRadius = Math.Max(2.0, half.Length());

            double clearanceMargin = mode == "LAND" ? 0.15 : (isPrecision ? 0.9 : 5.0);

            bool hasGrav = grav.LengthSquared() > 0.01;
            double gravMag = grav.Length();
            Vector3D planetUp = hasGrav ? (-Vector3D.Normalize(grav)) : ctrl.WorldMatrix.Up;

            Vector3D scanVec = curVel.LengthSquared() > 4.0 ? curVel : desiredVel;
            if (scanVec.LengthSquared() < 0.04)
                return desiredVel;

            Vector3D moveDir = Vector3D.Normalize(scanVec);
            double brakeAccel = Math.Max(0.25, GetDirectionalBrakeAccel(blocks, mass, grav, moveDir) * 0.7);
            double stopDist = (refSpeed * refSpeed) / (2.0 * brakeAccel);
            double scanRange = shipRadius + clearanceMargin + (stopDist * 1.2) + 2.0;

            Vector3D rightAxis = Vector3D.Cross(moveDir, planetUp);
            if (rightAxis.LengthSquared() < 0.01) rightAxis = ctrl.WorldMatrix.Right;
            else rightAxis.Normalize();
            Vector3D upAxis = Vector3D.Cross(rightAxis, moveDir);

            double spanUp    = Math.Max(0.8, half.Y * 0.85);
            double spanRight = Math.Max(0.8, half.X * 0.85);

            Vector3D[] rayOrigins =
            {
                shipCenter + upAxis * spanUp,
                shipCenter - upAxis * spanUp,
                shipCenter + rightAxis * spanRight,
                shipCenter - rightAxis * spanRight,
                shipCenter
            };

            var cameras = blocks.OfType<Sandbox.ModAPI.IMyCameraBlock>().Where(c => c.IsWorking).ToList();
            double minHullDist = double.MaxValue;
            Vector3D blockingNormal = Vector3D.Zero;

            // 1. Escaneo LiDAR en los 4 bordes del casco + centro
            foreach (var origin in rayOrigins)
            {
                Vector3D hitPt = CastLidarRay(grid, cameras, origin, moveDir, scanRange, out long hitId);
                if (hitPt == Vector3D.Zero) continue;

                if (flightState?.AuthorizedContactPos != null &&
                    Vector3D.Distance(hitPt, flightState.AuthorizedContactPos.Value) <= flightState.AuthorizedContactRadius)
                    continue;
                if (mode == "WORK_HOVER" && flightState != null && flightState.WorkTargetGridId != 0 && hitId == flightState.WorkTargetGridId)
                    continue;

                bool isFinalWorkStep = flightState?.RouteQueue != null && flightState.RouteIndex >= flightState.RouteQueue.Count - 1;
                if ((mode == "WELD" || mode == "GRIND") && flightState != null && flightState.WorkTargetGridId != 0 && hitId == flightState.WorkTargetGridId)
                    continue;

                double hullDist = DistanceFromShipHull(grid, hitPt);
                if (hullDist < minHullDist)
                {
                    minHullDist = hullDist;
                    blockingNormal = Vector3D.Normalize(shipCenter - hitPt);
                }
            }

            // 2. Protección directa contra el suelo bajo el casco (solo frena descenso vertical, nunca corta el crucero horizontal)
            if (hasGrav)
            {
                var planet = MyGamePruningStructure.GetClosestPlanet(shipCenter);
                if (planet != null)
                {
                    Vector3D downDir = -planetUp;
                    double downSpeed = Math.Max(0.0, Vector3D.Dot(curVel, downDir));
                    double vertBrake = Math.Max(0.5, GetDirectionalBrakeAccel(blocks, mass, grav, downDir) * 0.65);
                    double vertStopDist = (downSpeed * downSpeed) / (2.0 * vertBrake);

                    Vector3D groundProbe = shipCenter + downDir * Math.Max(15.0, vertStopDist + 10.0);
                    Vector3D surfPt = planet.GetClosestSurfacePointGlobal(ref groundProbe);
                    double groundDist = DistanceFromShipHull(grid, surfPt);

                    double freeVert = Math.Max(0.0, groundDist - clearanceMargin);
                    double maxDownSpd = Math.Sqrt(2.0 * vertBrake * freeVert);

                    double desiredDown = Vector3D.Dot(desiredVel, downDir);
                    if (desiredDown > maxDownSpd)
                        desiredVel -= downDir * (desiredDown - maxDownSpd);
                }
            }

            // 3. Única regla de frenado físico
            Vector3D safeVel = desiredVel;
            if (minHullDist < double.MaxValue)
            {
                double freeDist = Math.Max(0.0, minHullDist - clearanceMargin);
                double maxAllowedSpd = Math.Sqrt(2.0 * brakeAccel * freeDist);

                double closingDesired = Vector3D.Dot(safeVel, moveDir);
                if (closingDesired > maxAllowedSpd)
                    safeVel -= moveDir * (closingDesired - maxAllowedSpd);

                if (minHullDist < clearanceMargin)
                    safeVel -= moveDir * MathHelper.Clamp((clearanceMargin - minHullDist) * 1.5, 0.5, 10.0);

                // Sin salto ciego hacia arriba: ComputeSafeVelocity60Hz solo frena físicamente;
                // el esquive geométrico real lo hace A* 3D (TryPlanLocalPath3D / TryPlanWorkPath3D).
            }
            return safeVel;
        }

        // === CAPA BASE 3: CONTROLADOR SERVO PID DE EMPUJE (60 HZ) ===
        private void ApplyServoThrust60Hz(MyCubeGrid grid, Sandbox.ModAPI.IMyShipController ctrl, List<MyCubeBlock> blocks, Vector3D desiredVel, Vector3D grav, ref Vector3D integralErr)
        {
            Vector3D safeDesiredVel = ComputeSafeVelocity60Hz(grid, ctrl, blocks, desiredVel, grav, _activeNativeFlight);
            safeDesiredVel = ApplyBlockCollisionGuard60Hz(grid, safeDesiredVel, _activeNativeFlight);

            Vector3D curVel = grid.Physics != null ? (Vector3D)grid.Physics.LinearVelocity : Vector3D.Zero;
            Vector3D velError = safeDesiredVel - curVel;

            if (Vector3D.Dot(velError, integralErr) < 0)
                integralErr = Vector3D.Zero;

            integralErr += velError * (1.0 / 60.0);
            if (integralErr.Length() > 2.5)
                integralErr = Vector3D.Normalize(integralErr) * 2.5;

            Vector3D reqAccel = (velError * 3.0) + (integralErr * 1.5) - grav;
            double mass = Math.Max(500.0, grid.Physics?.Mass ?? 1000.0);

            var thrusters = blocks.OfType<Sandbox.ModAPI.IMyThrust>().Where(t => t.IsFunctional).ToList();
            if (thrusters.Count == 0) return;

            Vector3D reqForceN = reqAccel * mass;

            foreach (var c in blocks.OfType<Sandbox.ModAPI.IMyShipController>().Where(c => c.IsFunctional))
                c.DampenersOverride = false;

            // 6 ejes ortogonales de la grilla: 0=Fwd, 1=Back, 2=Up, 3=Down, 4=Left, 5=Right
            var wm = grid.WorldMatrix;
            Vector3D[] axes = { wm.Forward, wm.Backward, wm.Up, wm.Down, wm.Left, wm.Right };
            double[] capElectric = new double[6];
            double[] capHydro    = new double[6];

            int GetAxisIndex(Vector3D dir)
            {
                int bestIdx = 0;
                double bestDot = -2.0;
                for (int i = 0; i < 6; i++)
                {
                    double d = Vector3D.Dot(dir, axes[i]);
                    if (d > bestDot) { bestDot = d; bestIdx = i; }
                }
                return bestIdx;
            }

            // 1. Sumar capacidades una sola vez por eje (O(N))
            foreach (var t in thrusters)
            {
                if (!t.Enabled) t.Enabled = true;
                if (t.MaxEffectiveThrust <= 1.0f) continue;

                int ax = GetAxisIndex(t.WorldMatrix.Backward);
                string sub = t.BlockDefinition.SubtypeName ?? "";
                if (sub.IndexOf("Hydrogen", StringComparison.OrdinalIgnoreCase) >= 0)
                    capHydro[ax] += t.MaxEffectiveThrust;
                else
                    capElectric[ax] += t.MaxEffectiveThrust;
            }

            // 2. Aplicar empuje con prioridad Atmosférico/Iónico -> Hidrógeno (O(N))
            foreach (var t in thrusters)
            {
                if (t.MaxEffectiveThrust <= 1.0f)
                {
                    t.ThrustOverride = 1f;
                    continue;
                }

                Vector3D pushDir = t.WorldMatrix.Backward;
                double fAlong = Vector3D.Dot(reqForceN, pushDir);
                if (fAlong <= 1.0)
                {
                    t.ThrustOverride = 1f;
                    continue;
                }

                int ax = GetAxisIndex(pushDir);
                string sub = t.BlockDefinition.SubtypeName ?? "";
                bool isHydro = sub.IndexOf("Hydrogen", StringComparison.OrdinalIgnoreCase) >= 0;

                if (!isHydro)
                {
                    double pct = MathHelper.Clamp(fAlong / Math.Max(1.0, capElectric[ax]), 0.002, 1.0);
                    t.ThrustOverridePercentage = (float)pct;
                }
                else
                {
                    double hydroNeed = Math.Max(0.0, fAlong - capElectric[ax]);
                    if (hydroNeed <= 1.0)
                        t.ThrustOverride = 1f;
                    else
                        t.ThrustOverridePercentage = (float)MathHelper.Clamp(hydroNeed / Math.Max(1.0, capHydro[ax]), 0.002, 1.0);
                }
            }
        }

        // === BUCLE PRINCIPAL UNIFICADO A 60 HZ ===
        private void ProcessNativeAiFlightMonitor()
        {
            if (_activeFlights.Count == 0) return;
            var ids = _activeFlights.Keys.ToList();
            for (int i = 0; i < ids.Count; i++)
            {
                long gid = ids[i];
                if (!_activeFlights.ContainsKey(gid)) continue;
                _currentFlightGridId = gid;
                ProcessSingleNativeAiFlightMonitor();
            }
        }

        private void ProcessSingleNativeAiFlightMonitor()
        {
            if (_activeNativeFlight == null) return;

            var grid = MyEntities.GetEntityById(_activeNativeFlight.GridId) as MyCubeGrid;
            if (grid == null)
            {
                _activeNativeFlight = null;
                return;
            }

            var blocks = GetConstructBlocks(grid).ToList();
            var ctrl = blocks.OfType<Sandbox.ModAPI.IMyShipController>().FirstOrDefault(c => c.IsFunctional);
            if (ctrl == null)
            {
                _activeNativeFlight = null;
                StopNativeAi(grid);
                return;
            }

            var grav = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(grid.WorldMatrix.Translation);
            double gravMag = grav.Length();
            bool hasGrav = gravMag > 0.01;
            string mode = _activeNativeFlight.Mode;

            var aabbSize = grid.PositionComp.WorldAABB.Size;
            double shipHalfExtent = Math.Max(2.0, Math.Max(aabbSize.X, Math.Max(aabbSize.Y, aabbSize.Z)) * 0.5);

            // 1. NIVELADO HORIZONTAL (LEVEL)
            if (mode == "LEVEL")
            {
                bool leveled = ApplyHorizonLeveling60Hz(grid, ctrl, blocks, grav);
                if (leveled || (DateTime.UtcNow - _activeNativeFlight.StartedUtc).TotalSeconds > 2.5)
                {
                    string lbl = _activeNativeFlight.Label;
                    _activeNativeFlight = null;
                    StopNativeAi(grid);
                    OnNativeFlightCompleted(grid, string.IsNullOrEmpty(lbl) ? "Nave nivelada con el horizonte." : lbl);
                }
                return;
            }

            // 2. NAVEGACIÓN, PATRULLA, ATERRIZAJE, ACOPLAMIENTO Y TRABAJO (NAVIGATE / PATROL / LAND / DOCK / WELD / GRIND)
            if (mode == "NAVIGATE" || mode == "PATROL" || mode == "LAND" || mode == "DOCK" || mode == "WELD" || mode == "GRIND")
            {
                var route = _activeNativeFlight.RouteQueue;
                if (route == null || route.Count == 0)
                {
                    _activeNativeFlight = null;
                    StopNativeAi(grid);
                    return;
                }

                if (mode == "LAND")
                {
                    foreach (var g in blocks.OfType<SpaceEngineers.Game.ModAPI.Ingame.IMyLandingGear>().Where(g => g.IsFunctional))
                    {
                        if (g.IsLocked || g.LockMode == SpaceEngineers.Game.ModAPI.Ingame.LandingGearMode.ReadyToLock)
                        {
                            g.Lock();
                            if (g.IsLocked)
                            {
                                _activeNativeFlight = null;
                                StopNativeAi(grid);
                                OnNativeFlightCompleted(grid, "Aterrizaje completado. Trenes de aterrizaje anclados.");
                                return;
                            }
                        }
                    }
                }

                Vector3D shipPos = ctrl.GetPosition();
                Vector3D planetUp = hasGrav ? (-(Vector3D)grav / gravMag) : ctrl.WorldMatrix.Up;
                Sandbox.ModAPI.IMyShipConnector activeDockConn = null;
                Vector3D? customCurrentFwd = null;
                Vector3D? customWantFwd = null;

                // --- Lógica específica de DOCK ---
                if (mode == "DOCK")
                {
                    var targetGrid = MyEntities.GetEntityById(_activeNativeFlight.TargetGridId) as MyCubeGrid;
                    var targetConn = targetGrid?.GetFatBlocks<MyCubeBlock>()
                        .OfType<Sandbox.ModAPI.IMyShipConnector>()
                        .FirstOrDefault(c => c.EntityId == _activeNativeFlight.TargetConnectorId);

                    if (targetGrid == null || targetConn == null)
                    {
                        _activeNativeFlight = null;
                        StopNativeAi(grid);
                        return;
                    }

                    Vector3D destFwd = targetConn.WorldMatrix.Forward;
                    Vector3D wantConnFwd = -destFwd;
                    Vector3D destFace = GetConnectorTipPosition(targetConn);

                    route[route.Count - 1] = new MyWaypointInfo(_activeNativeFlight.Label, destFace);
                    _activeNativeFlight.AuthorizedContactPos = destFace;

                    bool destIsLarge = targetConn.CubeGrid.GridSizeEnum == VRage.Game.MyCubeSize.Large;
                    activeDockConn = blocks.OfType<Sandbox.ModAPI.IMyShipConnector>()
                        .Where(c => c.IsFunctional)
                        .Where(c =>
                        {
                            if (!destIsLarge) return true;
                            string sub = c.BlockDefinition.SubtypeName ?? "";
                            return c.CubeGrid.GridSizeEnum == VRage.Game.MyCubeSize.Large ||
                                   sub.IndexOf("ConnectorSmall", StringComparison.OrdinalIgnoreCase) < 0;
                        })
                        .OrderByDescending(c => c.Status == MyShipConnectorStatus.Connectable ? 2 : 0)
                        .ThenByDescending(c => Vector3D.Dot(c.WorldMatrix.Forward, wantConnFwd))
                        .FirstOrDefault();

                    if (activeDockConn == null)
                    {
                        string dockLabel = _activeNativeFlight.Label;
                        _activeNativeFlight = null;
                        StopNativeAi(grid);
                        AbortChainWithExplanation($"Acoplamiento con '{dockLabel}'", "No hay ningún conector compatible operativo en la nave.");
                        return;
                    }

                    if (!activeDockConn.Enabled) activeDockConn.Enabled = true;
                    shipPos = GetConnectorTipPosition(activeDockConn);
                    customCurrentFwd = activeDockConn.WorldMatrix.Forward;
                    customWantFwd = wantConnFwd;

                    if (activeDockConn.Status == MyShipConnectorStatus.Connected && activeDockConn.OtherConnector?.EntityId == targetConn.EntityId)
                    {
                        string lbl = _activeNativeFlight.Label;
                        _activeNativeFlight = null;
                        StopNativeAi(grid);
                        OnNativeFlightCompleted(grid, $"Acoplamiento completado con '{lbl}'.");
                        return;
                    }

                    if (activeDockConn.Status == MyShipConnectorStatus.Connectable || targetConn.Status == MyShipConnectorStatus.Connectable)
                    {
                        activeDockConn.Connect();
                        targetConn.Connect();
                        if (activeDockConn.Status == MyShipConnectorStatus.Connected || targetConn.Status == MyShipConnectorStatus.Connected)
                        {
                            string lbl = _activeNativeFlight.Label;
                            _activeNativeFlight = null;
                            StopNativeAi(grid);
                            OnNativeFlightCompleted(grid, $"Acoplamiento completado con '{lbl}'.");
                            return;
                        }
                    }
                }

                // --- Lógica específica de WELD / GRIND ---
                if (mode == "WELD" || mode == "GRIND")
                {
                    Vector3D aimTarget = _activeNativeFlight.WorkBlockPos ?? _activeNativeFlight.FinalTargetPos;
                    _activeNativeFlight.AuthorizedContactPos = aimTarget;
                    _activeNativeFlight.AuthorizedContactRadius = 5.5;
                    bool isFinalWorkWp = _activeNativeFlight.RouteIndex >= route.Count - 1;

                    Vector3D toolFwd = ctrl.WorldMatrix.Forward;
                    if (mode == "WELD")
                    {
                        var bestWelder = blocks.OfType<Sandbox.ModAPI.IMyShipWelder>()
                            .Where(w => w.IsFunctional)
                            .OrderBy(w => Vector3D.DistanceSquared(w.WorldMatrix.Translation, aimTarget))
                            .FirstOrDefault();
                        shipPos = grid.PositionComp.WorldAABB.Center;
                        if (bestWelder != null)
                            toolFwd = bestWelder.WorldMatrix.Forward;
                        foreach (var w in blocks.OfType<Sandbox.ModAPI.IMyShipWelder>().Where(w => w.IsFunctional))
                        {
                            Vector3D wHead = w.WorldMatrix.Translation + w.WorldMatrix.Forward * w.PositionComp.LocalAABB.HalfExtents.Z;
                            w.Enabled = Vector3D.Distance(wHead, aimTarget) <= 6.5;
                        }
                    }
                    else
                    {
                        var bestGrinder = blocks.OfType<Sandbox.ModAPI.IMyShipGrinder>()
                            .Where(g => g.IsFunctional)
                            .OrderBy(g => Vector3D.DistanceSquared(g.WorldMatrix.Translation, aimTarget))
                            .FirstOrDefault();
                        shipPos = grid.PositionComp.WorldAABB.Center;
                        if (bestGrinder != null)
                            toolFwd = bestGrinder.WorldMatrix.Forward;
                        foreach (var g in blocks.OfType<Sandbox.ModAPI.IMyShipGrinder>().Where(g => g.IsFunctional))
                        {
                            Vector3D gHead = g.WorldMatrix.Translation + g.WorldMatrix.Forward * g.PositionComp.LocalAABB.HalfExtents.Z;
                            g.Enabled = Vector3D.Distance(gHead, aimTarget) <= 6.0;
                        }
                    }

                    Vector3D toAim = aimTarget - shipPos;
                    if (toAim.LengthSquared() > 0.04)
                    {
                        Vector3D wantFwd = Vector3D.Normalize(toAim);
                        if (hasGrav)
                        {
                            double vertComp = Vector3D.Dot(wantFwd, planetUp);
                            Vector3D horizComp = wantFwd - planetUp * vertComp;
                            double massKg = Math.Max(500.0, grid.Physics?.Mass ?? 1000.0);
                            double maxUpThrust = 0.0;
                            foreach (var th in blocks.OfType<Sandbox.ModAPI.IMyThrust>().Where(th => th.IsFunctional && th.MaxEffectiveThrust > 1.0f))
                            {
                                double align = Vector3D.Dot(th.WorldMatrix.Backward, planetUp);
                                if (align > 0.0) maxUpThrust += th.MaxEffectiveThrust * align;
                            }
                            double weightN = massKg * gravMag;
                            // Reserva >= 15% de sustentación vertical y tope de inclinación dinámico hasta ±45° (cos/sin 45° = 0.707)
                            double minCos = MathHelper.Clamp((weightN * 1.15) / Math.Max(1.0, maxUpThrust), 0.707, 1.0);
                            double maxSinTilt = Math.Sqrt(Math.Max(0.0, 1.0 - minCos * minCos));
                            double safeTilt30 = Math.Min(0.707, maxSinTilt);

                            Vector3D horizDir;
                            if (horizComp.LengthSquared() > 0.001)
                            {
                                horizDir = Vector3D.Normalize(horizComp);
                            }
                            else
                            {
                                Vector3D flatFwd = ctrl.WorldMatrix.Forward - planetUp * Vector3D.Dot(ctrl.WorldMatrix.Forward, planetUp);
                                horizDir = flatFwd.LengthSquared() > 0.01 ? Vector3D.Normalize(flatFwd) : ctrl.WorldMatrix.Forward;
                            }

                            double targetVert = vertComp < -0.25 ? -safeTilt30 : (vertComp > 0.25 ? safeTilt30 : MathHelper.Clamp(vertComp, -safeTilt30, safeTilt30));
                            double horizScale = Math.Sqrt(Math.Max(0.0, 1.0 - targetVert * targetVert));
                            wantFwd = Vector3D.Normalize(horizDir * horizScale + planetUp * targetVert);
                        }
                        customCurrentFwd = toolFwd;
                        customWantFwd = wantFwd;
                    }
                }

                // --- Gestión común de cola de waypoints ---
                if (_activeNativeFlight.RouteIndex >= route.Count)
                {
                    if (_activeNativeFlight.LoopRoute)
                    {
                        _activeNativeFlight.RouteIndex = 0;
                    }
                    else if (mode == "DOCK" || mode == "WELD" || mode == "GRIND")
                    {
                        // En DOCK/WELD/GRIND mantener posición en el punto final hasta enganchar o terminar el bloque
                        _activeNativeFlight.RouteIndex = route.Count - 1;
                    }
                    else
                    {
                        string doneLabel = _activeNativeFlight.Label;
                        _activeNativeFlight = null;
                        StopNativeAi(grid);
                        OnNativeFlightCompleted(grid, $"Destino '{doneLabel}' alcanzado.");
                        return;
                    }
                }

                Vector3D wpPos = route[_activeNativeFlight.RouteIndex].Coords;
                bool isFinalWp = !_activeNativeFlight.LoopRoute && (_activeNativeFlight.RouteIndex == route.Count - 1);

                Vector3D toWp = wpPos - shipPos;
                Vector3D horizToWp = toWp - Vector3D.Dot(toWp, planetUp) * planetUp;
                double distToWp = toWp.Length();
                double horizDist = horizToWp.Length();

                // --- Orientación unificada (conector, herramienta o morro de la nave) ---
                bool keepLevelInWorkTransit = hasGrav && (mode == "WELD" || mode == "GRIND") && !isFinalWp;
                if (!keepLevelInWorkTransit && customCurrentFwd.HasValue && customWantFwd.HasValue)
                {
                    Vector3D curFwd = customCurrentFwd.Value;
                    Vector3D wantFwd = customWantFwd.Value;
                    Vector3D rotError = Vector3D.Dot(curFwd, wantFwd) < -0.80
                        ? (Math.Abs(Vector3D.Dot(wantFwd, planetUp)) >= 0.7 ? ctrl.WorldMatrix.Right : planetUp)
                        : Vector3D.Cross(curFwd, wantFwd);

                    bool isWorkMode = mode == "WELD" || mode == "GRIND";
                    // Nivelar SOLO el alabeo (roll) usando wantUp perpendicular a wantFwd:
                    // antes usaba planetUp * 3.0 y anulaba el cabeceo (pitch), impidiendo bajar a 30°/45°.
                    if (hasGrav && Math.Abs(Vector3D.Dot(wantFwd, planetUp)) < 0.95)
                    {
                        Vector3D wantRight = Vector3D.Cross(wantFwd, planetUp);
                        if (wantRight.LengthSquared() > 0.001)
                        {
                            wantRight.Normalize();
                            Vector3D wantUp = Vector3D.Cross(wantRight, wantFwd);
                            rotError += Vector3D.Cross(ctrl.WorldMatrix.Up, wantUp) * (isWorkMode ? 1.8 : 1.2);
                        }
                    }

                    Vector3D angVel = grid.Physics != null ? (Vector3D)grid.Physics.AngularVelocity : Vector3D.Zero;
                    double kp = isWorkMode ? 2.8 : 3.5;
                    double kd = isWorkMode ? 3.5 : 2.0;
                    double maxGyro = isWorkMode ? 1.1 : 1.2;
                    Vector3D targetRot = (rotError * kp) - (angVel * kd);

                    foreach (var g in blocks.OfType<Sandbox.ModAPI.IMyGyro>().Where(g => g.IsWorking))
                    {
                        g.GyroOverride = true;
                        g.Pitch = (float)MathHelper.Clamp(Vector3D.Dot(targetRot, g.WorldMatrix.Left),    -maxGyro, maxGyro);
                        g.Yaw   = (float)MathHelper.Clamp(Vector3D.Dot(targetRot, g.WorldMatrix.Down),    -maxGyro, maxGyro);
                        g.Roll  = (float)MathHelper.Clamp(Vector3D.Dot(targetRot, g.WorldMatrix.Forward), -maxGyro, maxGyro);
                    }
                }
                else
                {
                    ApplyHorizonLeveling60Hz(grid, ctrl, blocks, grav, horizDist > 10.0 ? (Vector3D?)horizToWp : null);
                }

                // --- Avance y curva parabólica de frenado común ---
                bool isWorkOrDock = mode == "DOCK" || mode == "WELD" || mode == "GRIND";
                bool isLocalAstarNav = mode == "NAVIGATE" && route.Any(w => w.Name == "NavPath");
                bool isTightPath = isWorkOrDock || isLocalAstarNav;
                double finalReach = mode == "DOCK" ? 0.08 : ((mode == "WELD" || mode == "GRIND") ? 0.15 : (isLocalAstarNav ? 3.5 : Math.Max(5.0, shipHalfExtent * 0.5)));
                bool isNavPathWp = !isFinalWp && route[_activeNativeFlight.RouteIndex].Name == "NavPath";
                double passReach  = (isLocalAstarNav || isNavPathWp) ? 3.5 : (isWorkOrDock ? 1.2 : Math.Max(35.0, shipHalfExtent * 2.5));
                bool reachedWp = isFinalWp
                    ? (distToWp <= finalReach)
                    : (isTightPath ? distToWp <= passReach : horizDist <= passReach);

                if (reachedWp || ((mode == "WELD" || mode == "GRIND") && isFinalWp && _activeNativeFlight.InWorkInsertPhase))
                {
                    if (mode == "DOCK" && customCurrentFwd.HasValue && customWantFwd.HasValue)
                    {
                        double dot = Vector3D.Dot(customCurrentFwd.Value, customWantFwd.Value);
                        if (dot < 0.98)
                        {
                            // Fase 0: orientar. Solo gyros (el bloque de orientación
                            // anterior ya está aplicando gyros). No aplicar thrust.
                            // La nave se queda quieta mientras orienta.
                            if (TryEscapeIfRotationStuck(grid, ctrl, blocks, route, _activeNativeFlight, shipPos, customCurrentFwd.Value, planetUp, dot))
                                return;
                            ApplyServoThrust60Hz(grid, ctrl, blocks, Vector3D.Zero, grav, ref _activeNativeFlight.IntegralVelError);
                            return;
                        }
                    }
                    if ((mode == "WELD" || mode == "GRIND") && isFinalWp)
                    {
                        _activeNativeFlight.InWorkInsertPhase = true;
                        // Fase 2 (inserción recta 1D): acercar la punta real del soldador/amoladora al bloque
                        Vector3D aimPt = _activeNativeFlight.WorkBlockPos ?? _activeNativeFlight.FinalTargetPos;
                        Vector3D activeTip = shipPos;
                        if (mode == "WELD")
                        {
                            var bw = blocks.OfType<Sandbox.ModAPI.IMyShipWelder>()
                                .Where(w => w.IsFunctional)
                                .OrderBy(w => Vector3D.DistanceSquared(w.WorldMatrix.Translation, aimPt))
                                .FirstOrDefault();
                            if (bw != null)
                                activeTip = bw.WorldMatrix.Translation + bw.WorldMatrix.Forward * bw.PositionComp.LocalAABB.HalfExtents.Z;
                        }
                        else
                        {
                            var bg = blocks.OfType<Sandbox.ModAPI.IMyShipGrinder>()
                                .Where(g => g.IsFunctional)
                                .OrderBy(g => Vector3D.DistanceSquared(g.WorldMatrix.Translation, aimPt))
                                .FirstOrDefault();
                            if (bg != null)
                                activeTip = bg.WorldMatrix.Translation + bg.WorldMatrix.Forward * bg.PositionComp.LocalAABB.HalfExtents.Z;
                        }

                        if (customCurrentFwd.HasValue && customWantFwd.HasValue)
                        {
                            double alignDot = Vector3D.Dot(customCurrentFwd.Value, customWantFwd.Value);
                            if (alignDot < 0.84)
                            {
                                // Terminar de alinear la proa antes de avanzar recto hacia el bloque (si está trabada rotando, retroceder)
                                if (TryEscapeIfRotationStuck(grid, ctrl, blocks, route, _activeNativeFlight, shipPos, customCurrentFwd.Value, planetUp, alignDot))
                                    return;
                                ApplyServoThrust60Hz(grid, ctrl, blocks, Vector3D.Zero, grav, ref _activeNativeFlight.IntegralVelError);
                                return;
                            }
                        }
                        double tipDist = Vector3D.Distance(activeTip, aimPt);
                        var workGridObj = _activeNativeFlight.WorkTargetGridId != 0
                            ? MyEntities.GetEntityById(_activeNativeFlight.WorkTargetGridId) as MyCubeGrid
                            : null;
                        double targetBlockHalf = (workGridObj != null && workGridObj.GridSizeEnum == VRage.Game.MyCubeSize.Large) ? 1.25 : 0.25;
                        double toolReachPad = mode == "GRIND"
                            ? (grid.GridSizeEnum == VRage.Game.MyCubeSize.Large ? 1.0 : 0.25)
                            : (grid.GridSizeEnum == VRage.Game.MyCubeSize.Large ? 1.6 : 0.7);
                        double desiredTipDist = targetBlockHalf + toolReachPad;
                        if (tipDist > desiredTipDist + 0.25)
                        {
                            Vector3D insDir = _activeNativeFlight.WorkInsertDir.HasValue && _activeNativeFlight.WorkInsertDir.Value.LengthSquared() > 0.1
                                ? Vector3D.Normalize(_activeNativeFlight.WorkInsertDir.Value)
                                : Vector3D.Normalize(aimPt - activeTip);
                            double creepSpd = MathHelper.Clamp((tipDist - desiredTipDist) * 0.6, 0.35, 0.9);
                            ApplyServoThrust60Hz(grid, ctrl, blocks, insDir * creepSpd, grav, ref _activeNativeFlight.IntegralVelError);
                            return;
                        }

                        // Punta a distancia de trabajo: mantener hover estacionario
                        ApplyServoThrust60Hz(grid, ctrl, blocks, Vector3D.Zero, grav, ref _activeNativeFlight.IntegralVelError);
                        return;
                    }
                    if (mode == "WELD" || mode == "GRIND")
                        Dbg($"[Pilot60Hz] Waypoint intermedio '{route[_activeNativeFlight.RouteIndex].Name}' superado (dist={distToWp:0.00}m), bajando al bloque.");
                    _activeNativeFlight.RouteIndex++;
                    return;
                }

                double maxSpd = _activeNativeFlight.MaxCruiseSpeed;
                if (mode == "DOCK" && isFinalWp) maxSpd = 1.2;
                else if (mode == "WELD" || mode == "GRIND") maxSpd = isFinalWp ? (distToWp < 6.0 ? 1.5 : 3.5) : (distToWp < 10.0 ? 2.5 : 5.0);

                double targetSpd;
                if (isFinalWp || isTightPath)
                {
                    double mass = Math.Max(500.0, grid.Physics?.Mass ?? 1000.0);
                    Vector3D travelDir = toWp / distToWp;
                    double realBrakeAccel = Math.Max(0.6, GetDirectionalBrakeAccel(blocks, mass, grav, travelDir) * 0.45);
                    double minSpd = isTightPath ? 0.2 : 1.5;
                    targetSpd = MathHelper.Clamp(Math.Sqrt(2.0 * realBrakeAccel * distToWp), minSpd, maxSpd);
                }
                else
                {
                    double minCruise = Math.Min(18.0, maxSpd);
                    targetSpd = MathHelper.Clamp(distToWp * 0.85, minCruise, maxSpd);
                }

                // Retroalimentación de roce/enganche en maniobras cercanas (WELD / GRIND / DOCK)
                if (isTightPath)
                {
                    var bc = _activeNativeFlight.SafeBreadcrumbs;
                    double vNow = grid.Physics != null ? grid.Physics.LinearVelocity.Length() : 0.0;
                    if (vNow > 0.25 && (bc.Count == 0 || Vector3D.DistanceSquared(bc[bc.Count - 1], shipPos) >= 4.0))
                    {
                        bc.Add(shipPos);
                        if (bc.Count > 16) bc.RemoveAt(0);
                    }
                }
                if (isTightPath && distToWp > 0.25 && hasGrav)
                {
                    double realSpd = grid.Physics != null ? grid.Physics.LinearVelocity.Length() : 0.0;
                    if (realSpd < 0.18)
                    {
                        if (!_activeNativeFlight.StuckSinceUtc.HasValue)
                            _activeNativeFlight.StuckSinceUtc = DateTime.UtcNow;
                        else if ((DateTime.UtcNow - _activeNativeFlight.StuckSinceUtc.Value).TotalSeconds > 1.0)
                        {
                            _activeNativeFlight.StuckSinceUtc = null;
                            _activeNativeFlight.IntegralVelError = Vector3D.Zero;
                            _activeNativeFlight.UnstuckCount++;
                            string wpName = route[_activeNativeFlight.RouteIndex].Name;

                            if (_activeNativeFlight.UnstuckCount <= 2)
                            {
                                Vector3D fwdDir = toWp / distToWp;
                                Vector3D sideDir = Vector3D.Cross(fwdDir, planetUp);
                                if (sideDir.LengthSquared() < 0.01) sideDir = ctrl.WorldMatrix.Right;
                                else sideDir.Normalize();
                                var escCams = blocks.OfType<Sandbox.ModAPI.IMyCameraBlock>().Where(c => c.IsWorking).ToList();
                                Vector3D[] escapeDirs = _activeNativeFlight.UnstuckCount == 1
                                    ? new[] { -fwdDir, sideDir, -sideDir, planetUp, -planetUp }
                                    : new[] { sideDir, -sideDir, -fwdDir, -planetUp, planetUp };
                                Vector3D bestEscDir = -fwdDir;
                                double bestEscClear = -1.0;
                                for (int ei = 0; ei < escapeDirs.Length; ei++)
                                {
                                    Vector3D hitPt = CastLidarRay(grid, escCams, shipPos, escapeDirs[ei], 12.0, out _);
                                    double dRay = hitPt == Vector3D.Zero ? 12.0 : Vector3D.Distance(shipPos, hitPt);
                                    if (dRay > bestEscClear) { bestEscClear = dRay; bestEscDir = escapeDirs[ei]; }
                                    if (ei == 0 && dRay >= 3.0) break;
                                    if (dRay >= 10.0) break;
                                }
                                double escDist = MathHelper.Clamp(bestEscClear > 0 ? bestEscClear * 0.5 : 4.0, 3.0, 5.0);
                                Vector3D escapePos = shipPos + bestEscDir * escDist;
                                var bcEsc = _activeNativeFlight.SafeBreadcrumbs;
                                while (bcEsc.Count > 0 && Vector3D.DistanceSquared(bcEsc[bcEsc.Count - 1], shipPos) < 4.0)
                                    bcEsc.RemoveAt(bcEsc.Count - 1);
                                if (bcEsc.Count > 0)
                                {
                                    escapePos = bcEsc[bcEsc.Count - 1];
                                    bcEsc.RemoveAt(bcEsc.Count - 1);
                                    escDist = Vector3D.Distance(shipPos, escapePos);
                                    bestEscClear = escDist;
                                }
                                if (!isFinalWp && wpName == "NavPath" && (mode == "DOCK" || mode == "NAVIGATE") && _activeNativeFlight.UnstuckCount == 2)
                                {
                                    var goalWp = route[route.Count - 1];
                                    int maxR = mode == "DOCK" ? 3 : 8;
                                    if (TryPlanLocalPath3D(grid, goalWp.Coords, goalWp.Name, out var newWps, out string rpReason, maxR) && newWps != null && newWps.Count > 0)
                                    {
                                        route.Clear();
                                        route.AddRange(newWps);
                                        if (mode == "DOCK")
                                        {
                                            route[route.Count - 1] = new MyWaypointInfo("NavPath", route[route.Count - 1].Coords);
                                            route.Add(goalWp);
                                        }
                                        route.Insert(0, new MyWaypointInfo("UnstuckHop", escapePos));
                                        _activeNativeFlight.RouteIndex = 0;
                                        Dbg($"[Pilot60Hz] Roce #2 en '{wpName}': escapando {escDist:0.0} m (libre={bestEscClear:0.0}m) y replanificando A* 3D ({rpReason}, {route.Count} wps).");
                                        return;
                                    }
                                }
                                route.Insert(_activeNativeFlight.RouteIndex, new MyWaypointInfo("UnstuckHop", escapePos));
                                Dbg($"[Pilot60Hz] Roce detectado (#{_activeNativeFlight.UnstuckCount}, wp='{wpName}', dist={distToWp:0.00}m, vel={realSpd:0.00}m/s): escapando {escDist:0.0} m (libre={bestEscClear:0.0}m).");
                                return;
                            }

                            Dbg($"[Pilot60Hz] Límite de reposicionamiento alcanzado en '{wpName}' (dist={distToWp:0.00}m, vel={realSpd:0.00}m/s). Manteniendo hover seguro.");
                            ApplyServoThrust60Hz(grid, ctrl, blocks, Vector3D.Zero, grav, ref _activeNativeFlight.IntegralVelError);
                            return;
                        }
                    }
                    else
                    {
                        _activeNativeFlight.StuckSinceUtc = null;
                    }
                }
                else
                {
                    _activeNativeFlight.StuckSinceUtc = null;
                }
                Vector3D desiredVel = (toWp / distToWp) * targetSpd;
                ApplyServoThrust60Hz(grid, ctrl, blocks, desiredVel, grav, ref _activeNativeFlight.IntegralVelError);
                return;
            }

            // 3. DESPLAZAMIENTO RELATIVO CON PERFIL PARABÓLICO (MOVE_REL)
            if (mode == "MOVE_REL")
            {
                ApplyHorizonLeveling60Hz(grid, ctrl, blocks, grav);
                Vector3D toGoal = _activeNativeFlight.FinalTargetPos - ctrl.GetPosition();
                double dist = toGoal.Length();

                if (dist <= 0.35 && (grid.Physics?.LinearVelocity.Length() ?? 0f) < 0.25f)
                {
                    string lbl = _activeNativeFlight.Label;
                    _activeNativeFlight = null;
                    StopNativeAi(grid);
                    OnNativeFlightCompleted(grid, $"Desplazamiento '{lbl}' completado.");
                    return;
                }

                Vector3D desiredVel = Vector3D.Zero;
                if (dist > 0.02)
                {
                    Vector3D dir = toGoal / dist;
                    double mass = Math.Max(500.0, grid.Physics?.Mass ?? 1000.0);
                    double brakeAccel = Math.Max(1.0, GetDirectionalBrakeAccel(blocks, mass, grav, dir) * 0.65);
                    double targetSpd = MathHelper.Clamp(Math.Sqrt(2.0 * brakeAccel * dist), 0.25, 100.0);
                    desiredVel = dir * targetSpd;
                }

                ApplyServoThrust60Hz(grid, ctrl, blocks, desiredVel, grav, ref _activeNativeFlight.IntegralVelError);
                return;
            }

            // 5. SEGUIMIENTO DE ENTIDADES EN TIEMPO REAL (FOLLOW_ENTITY)
            if (mode == "FOLLOW_ENTITY")
            {
                var targetEnt = MyEntities.GetEntityById(_activeNativeFlight.TargetGridId);
                if (targetEnt == null || targetEnt.Closed)
                {
                    string lbl = _activeNativeFlight.Label;
                    _activeNativeFlight = null;
                    StopNativeAi(grid);
                    OnNativeFlightCompleted(grid, $"Seguimiento de '{lbl}' finalizado: objetivo fuera de rango.");
                    return;
                }

                var topEnt = targetEnt.GetTopMostParent() ?? targetEnt;
                Vector3D targetPos = topEnt.WorldMatrix.Translation;
                Vector3D targetVel = topEnt.Physics != null ? (Vector3D)topEnt.Physics.LinearVelocity : Vector3D.Zero;

                Vector3D shipPos = ctrl.GetPosition();
                Vector3D planetUp = hasGrav ? (-(Vector3D)grav / gravMag) : ctrl.WorldMatrix.Up;

                Vector3D toTarget = targetPos - shipPos;
                ApplyHorizonLeveling60Hz(grid, ctrl, blocks, grav, toTarget.LengthSquared() > 4.0 ? (Vector3D?)toTarget : null);

                Vector3D horizVec = toTarget - Vector3D.Dot(toTarget, planetUp) * planetUp;
                double horizDist = horizVec.Length();

                Vector3D goalPos = targetPos + (planetUp * _activeNativeFlight.FollowAltitude);
                if (horizDist > 1.0)
                    goalPos -= (horizVec / horizDist) * _activeNativeFlight.FollowDistance;

                if (hasGrav)
                {
                    var planet = MyGamePruningStructure.GetClosestPlanet(goalPos);
                    if (planet != null)
                    {
                        var gCopy = goalPos;
                        var surfAtGoal = planet.GetClosestSurfacePointGlobal(ref gCopy);
                        if (Vector3D.Dot(goalPos - surfAtGoal, planetUp) < _activeNativeFlight.FollowAltitude)
                            goalPos = surfAtGoal + planetUp * _activeNativeFlight.FollowAltitude;
                    }
                }

                Vector3D toGoal = goalPos - shipPos;
                double distToGoal = toGoal.Length();

                Vector3D approachVel = distToGoal > 2.0
                    ? (toGoal / distToGoal) * MathHelper.Clamp(distToGoal * 0.75, 0.5, 65.0)
                    : Vector3D.Zero;

                ApplyServoThrust60Hz(grid, ctrl, blocks, targetVel + approachVel, grav, ref _activeNativeFlight.IntegralVelError);
            }
        }

        private static Vector3D GetConnectorTipPosition(Sandbox.ModAPI.IMyShipConnector conn)
        {
            var localBox = conn.PositionComp.LocalAABB;
            double halfLength = (localBox.Max.Z - localBox.Min.Z) * 0.5;
            return conn.PositionComp.WorldAABB.Center + (conn.WorldMatrix.Forward * halfLength);
        }

        private bool SetNativeAiEscortMode(MyCubeGrid grid, float speedLimit, float followDistance, out string error)
        {
            long playerCharId = Sandbox.Game.World.MySession.Static?.LocalHumanPlayer?.Character?.EntityId ?? 0;
            return StartFollowEntity(grid, playerCharId, "Capitán", followDistance, 15.0, out error);
        }

        private bool SetNativeAiCombatMode(MyCubeGrid grid, bool offensiveAttack, float speedLimit, out string error)
        {
            error = "";
            if (grid == null) { error = "Grilla no válida"; return false; }

            var blocks = GetConstructBlocks(grid).ToList();
            var ai = new NativeAiCluster(blocks);
            if (ai.Flight == null)
            {
                error = "Se requiere un bloque 'AI Flight (Move)' operativo para combate autónomo";
                return false;
            }
            if (offensiveAttack && ai.Offensive == null)
            {
                error = "Esta nave no tiene un bloque 'AI Offensive (Combat)' operativo";
                return false;
            }
            if (!offensiveAttack && ai.Defensive == null)
            {
                error = "Esta nave no tiene un bloque 'AI Defensive (Combat)' operativo";
                return false;
            }

            _activeFlights.Remove(grid.EntityId);
            if (_currentFlightGridId == grid.EntityId) _currentFlightGridId = 0;
            ReleaseManualFlightOverrides(blocks, true);
            ConfigureAiClusterExclusivity(blocks, offensiveAttack ? AiRoleMode.CombatAttack : AiRoleMode.CombatDefend);

            ai.Flight.Enabled = true;
            ai.Flight.SpeedLimit = MathHelper.Clamp(speedLimit, 10f, 100f);
            ai.Flight.CollisionAvoidance = true;
            ai.Flight.PrecisionMode = false;
            ai.Flight.AlignToPGravity = true;
            if (ai.Flight.GetProperty("ActivateBehavior") != null)
                ai.Flight.SetValueBool("ActivateBehavior", true);

            if (offensiveAttack)
            {
                ai.Offensive.Enabled = true;
                if (ai.Offensive.GetProperty("ActivateBehavior") != null)
                    ai.Offensive.SetValueBool("ActivateBehavior", true);
                foreach (var gun in blocks.OfType<Sandbox.ModAPI.IMyUserControllableGun>().Where(g => g.IsFunctional))
                    gun.Enabled = true;
            }
            else
            {
                ai.Defensive.Enabled = true;
                if (ai.Defensive.GetProperty("ActivateBehavior") != null)
                    ai.Defensive.SetValueBool("ActivateBehavior", true);
            }

            return true;
        }

        private void StopNativeAi(MyCubeGrid grid)
        {
            if (grid == null) return;
            _activeFlights.Remove(grid.EntityId);
            if (_currentFlightGridId == grid.EntityId) _currentFlightGridId = 0;
            var blocks = GetConstructBlocks(grid).ToList();
            ConfigureAiClusterExclusivity(blocks, AiRoleMode.Idle);
            ReleaseManualFlightOverrides(blocks, true);

            foreach (var w in blocks.OfType<Sandbox.ModAPI.IMyShipWelder>()) w.Enabled = false;
            foreach (var g in blocks.OfType<Sandbox.ModAPI.IMyShipGrinder>()) g.Enabled = false;
        }
    }
}
