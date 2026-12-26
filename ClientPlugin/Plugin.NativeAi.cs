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
            public int ServoStage; // DOCK_SERVO: 0=Orientar, 1=Centrar(3.5m), 2=Inserción
            public Vector3D IntegralVelError;
            public bool IsWeldWork;
            public double FollowDistance = 50.0;
            public double FollowAltitude = 15.0;
            public bool AllowCollision;
            public Vector3D? UndockRetreatPos;
        }

        private ActiveNativeFlight _activeNativeFlight;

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

            // En distancias cortas o sin gravedad, ir directo guiado por el radar LiDAR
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

            // En viajes largos (> 250 m), generar waypoints intermedios a altura suave sobre el terreno local
            // para que el radar LiDAR pueda rodear montañas, cruzar valles o entrar en cuevas sin techos artificiales
            Vector3D planetCenter = planet.PositionComp.GetPosition();
            double skyRadius = planet.MaximumRadius + 1000.0;
            int steps = Math.Max(2, Math.Min(12, (int)(dist / 350.0)));

            for (int s = 1; s < steps; s++)
            {
                double t = (double)s / steps;
                Vector3D chordPt = Vector3D.Lerp(startPos, endPos, t);
                Vector3D radialDir = Vector3D.Normalize(chordPt - planetCenter);
                Vector3D skyPt = planetCenter + radialDir * skyRadius;
                Vector3D surfPt = planet.GetClosestSurfacePointGlobal(ref skyPt);
                double safeH = Math.Max(clearanceMeters, 15.0);
                route.Add(new MyWaypointInfo($"Nav_{s}", surfPt + radialDir * safeH));
            }

            route.Add(new MyWaypointInfo(finalLabel, endPos));
            return route;
        }

        // === 1. NAVEGACIÓN POR WAYPOINTS A 60 HZ (SIN BLOQUES DE IA) ===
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
            var ctrl = blocks.OfType<Sandbox.ModAPI.IMyShipController>().FirstOrDefault(c => c.IsFunctional);
            if (ctrl == null)
            {
                error = "No hay cabina o control remoto operativo en la nave";
                return false;
            }

            ConfigureAiClusterExclusivity(blocks, AiRoleMode.Idle);
            PrepareShipForFlight(blocks);

            if (!loopPatrol && flightModeTag == "NAVIGATE")
                TryAutoJumpToTarget(grid, blocks, worldTarget, label);

            float safeMinAlt = minAltitude > 0f ? minAltitude : 180f;
            List<MyWaypointInfo> waypointsToLoad;
            if (customWaypoints != null)
            {
                waypointsToLoad = new List<MyWaypointInfo> { new MyWaypointInfo(label, worldTarget) };
                waypointsToLoad.AddRange(customWaypoints);
            }
            else if (!loopPatrol && collisionAvoidance && !precisionMode)
            {
                waypointsToLoad = BuildSafePlanetPath(grid.WorldMatrix.Translation, worldTarget, label, safeMinAlt);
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
                MaxCruiseSpeed = MathHelper.Clamp(speedLimit, 2f, 100f),
                StartedUtc = DateTime.UtcNow,
                TargetGridId = targetGridId,
                IntegralVelError = Vector3D.Zero,
                AllowCollision = !collisionAvoidance
            };

            Dbg($"[Pilot60Hz] Ruta ({_activeNativeFlight.Mode}) -> '{label}' ({waypointsToLoad.Count} waypoints, maxSpd={speedLimit:0}m/s)");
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
            var ctrl = blocks.OfType<Sandbox.ModAPI.IMyShipController>().FirstOrDefault(c => c.IsFunctional);
            if (ctrl == null)
            {
                error = "No hay cabina o control remoto operativo en la nave";
                return false;
            }

            ConfigureAiClusterExclusivity(blocks, AiRoleMode.Idle);

            Vector3D? retreatPos = null;
            if (mode == "DOCK_SERVO")
            {
                var connectedOld = blocks.OfType<Sandbox.ModAPI.IMyShipConnector>()
                    .FirstOrDefault(c => c.Status == MyShipConnectorStatus.Connected);
                if (connectedOld != null)
                {
                    retreatPos = ctrl.GetPosition() - (connectedOld.WorldMatrix.Forward * 8.0);
                }
            }

            if (mode == "LAND")
            {
                foreach (var gear in blocks.OfType<SpaceEngineers.Game.ModAPI.Ingame.IMyLandingGear>().Where(g => g.IsFunctional))
                    gear.AutoLock = true;
            }
            else if (mode != "LEVEL" && mode != "WORK_HOVER")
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
            var ctrl = blocks.OfType<Sandbox.ModAPI.IMyShipController>().FirstOrDefault(c => c.IsFunctional);
            if (ctrl == null)
            {
                error = "No hay cabina o control remoto operativo en la nave";
                return false;
            }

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
                if (dist < 5000.0) return false; // Distancia mínima de salto en SE = 5 km

                // Verificar que ni el origen ni el destino estén en gravedad natural (> 0.05g)
                var gravStart = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(grid.WorldMatrix.Translation);
                var gravEnd   = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(worldTarget);
                if (gravStart.Length() > 0.5f || gravEnd.Length() > 0.5f)
                    return false;

                var jumpDrive = blocks.OfType<Sandbox.ModAPI.IMyJumpDrive>()
                    .FirstOrDefault(jd => jd.IsWorking && jd.Status == Sandbox.ModAPI.Ingame.MyJumpDriveStatus.Ready);
                if (jumpDrive == null)
                    return false;

                // Configurar destino del motor de salto mediante GPS temporal o propiedad interna
                var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                var jdType = jumpDrive.GetType();

                // Intentar asignar coordenadas directamente en MyJumpDrive (JumpTarget / StoredJumpTarget)
                var targetProp = jdType.GetProperty("JumpTarget", flags);
                if (targetProp != null && targetProp.CanWrite)
                {
                    targetProp.SetValue(jumpDrive, (Vector3D?)worldTarget);
                }
                else
                {
                    var storedField = jdType.GetField("m_storedJumpTarget", flags) ?? jdType.GetField("m_jumpTarget", flags);
                    if (storedField != null)
                        storedField.SetValue(jumpDrive, (Vector3D?)worldTarget);
                }

                // Ejecutar salto sin diálogo de confirmación (usePilot = false)
                jumpDrive.Jump(false);
                Dbg($"[JumpDrive] Salto automático iniciado en '{grid.DisplayName}' hacia '{label}' ({dist / 1000.0:0.1} km)");
                return true;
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

            // Opcionalmente orientar la nariz suavemente hacia el rumbo de viaje (solo guiñada horizontal, sin cabecear)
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

            // 1. Buscar la cámara funcional mejor orientada hacia 'direction' que tenga carga suficiente
            Sandbox.ModAPI.IMyCameraBlock bestCam = null;
            double bestDot = 0.35; // Cono de visión de ~70° de la cámara

            foreach (var cam in cameras)
            {
                if (!cam.EnableRaycast) cam.EnableRaycast = true;
                double dot = Vector3D.Dot(cam.WorldMatrix.Forward, direction);
                if (dot > bestDot && cam.CanScan(maxRange))
                {
                    bestDot = dot;
                    bestCam = cam;
                }
            }

            if (bestCam != null)
            {
                try
                {
                    // Calcular pitch y yaw relativos a la cámara para apuntar exactamente en 'direction'
                    Vector3D localDir = Vector3D.TransformNormal(direction, MatrixD.Transpose(bestCam.WorldMatrix));
                    float yawDeg = (float)MathHelper.ToDegrees(Math.Atan2(-localDir.X, -localDir.Z));
                    float pitchDeg = (float)MathHelper.ToDegrees(Math.Asin(MathHelper.Clamp(localDir.Y, -1.0, 1.0)));

                    if (Math.Abs(yawDeg) <= 45f && Math.Abs(pitchDeg) <= 45f && bestCam.CanScan(maxRange))
                    {
                        var info = bestCam.Raycast(maxRange, pitchDeg, yawDeg);
                        if (!info.IsEmpty() && info.HitPosition.HasValue && info.EntityId != grid.EntityId)
                        {
                            hitEntityId = info.EntityId;
                            return info.HitPosition.Value;
                        }
                        return Vector3D.Zero;
                    }
                }
                catch { }
            }

            // 2. Respaldo físico de radar si ninguna cámara cubre ese ángulo o se agotó la carga temporalmente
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
            Vector3D stopThrustDir = -dir; // Dirección en la que deben empujar los propulsores para frenar

            double stopThrustN = 0.0;
            foreach (var t in blocks.OfType<Sandbox.ModAPI.IMyThrust>().Where(t => t.IsFunctional))
            {
                double align = Vector3D.Dot(t.WorldMatrix.Backward, stopThrustDir);
                if (align > 0.2)
                    stopThrustN += t.MaxEffectiveThrust * align;
            }

            // Contribución de la gravedad al frenado en esta dirección (negativa si bajamos, positiva si subimos)
            double gravAssist = Vector3D.Dot((Vector3D)grav, stopThrustDir);
            double netAccel = (stopThrustN / Math.Max(500.0, massKg)) + gravAssist;
            return Math.Max(0.25, netAccel);
        }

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
            bool isFinalDockInsert = (mode == "DOCK_SERVO" && flightState.ServoStage == 2);
            bool isLanding = (mode == "LAND");

            var aabbSize = grid.PositionComp.WorldAABB.Size;
            double shipHalfExtent = Math.Max(2.0, Math.Max(aabbSize.X, Math.Max(aabbSize.Y, aabbSize.Z)) * 0.5);
            Vector3D shipCenter = grid.PositionComp.WorldAABB.Center;

            Vector3D curVel = grid.Physics != null ? (Vector3D)grid.Physics.LinearVelocity : Vector3D.Zero;
            double curSpeed = curVel.Length();
            double refSpeed = Math.Max(curSpeed, desiredVel.Length());
            double mass = Math.Max(500.0, grid.Physics?.Mass ?? 1000.0);

            // Margen dinámico continuo según velocidad:
            // - A <= 2 m/s (acople, soldadura, aterrizaje): +0.6 m fuera del casco (o -0.25 m en inserción final)
            // - A 50+ m/s (crucero/persecución): hasta +18 m fuera del casco
            double speedFactor = MathHelper.Clamp((refSpeed - 1.5) / 45.0, 0.0, 1.0);
            double dynamicHullBuffer = isFinalDockInsert
                ? -0.25
                : (0.6 + speedFactor * 17.5);

            double minMargin = Math.Max(0.25, shipHalfExtent + dynamicHullBuffer);

            bool hasGrav = grav.LengthSquared() > 0.01;
            double gravMag = grav.Length();
            Vector3D planetUp = hasGrav ? (-(Vector3D)grav / gravMag) : ctrl.WorldMatrix.Up;

            Vector3D safeVel = desiredVel;
            var cameras = blocks.OfType<Sandbox.ModAPI.IMyCameraBlock>().Where(c => c.IsWorking).ToList();

            // === 1. PROTECCIÓN VERTICAL PLANETARIA Y SUBTERRÁNEA (TÚNELES / CUEVAS) ===
            if (hasGrav && !isFinalDockInsert)
            {
                double rawVertBrake = GetDirectionalBrakeAccel(blocks, mass, grav, -planetUp);
                double safeVertBrake = Math.Max(1.0, rawVertBrake * 0.45);

                double maxDiveSpeed = MathHelper.Clamp(safeVertBrake * 6.5, 12.0, 55.0);
                double desiredDownSpeed = -Vector3D.Dot(safeVel, planetUp);
                if (desiredDownSpeed > maxDiveSpeed)
                {
                    safeVel += planetUp * (desiredDownSpeed - maxDiveSpeed);
                    desiredDownSpeed = maxDiveSpeed;
                }

                var planet = MyGamePruningStructure.GetClosestPlanet(shipCenter);
                if (planet != null && !isLanding)
                {
                    var pCopy = shipCenter;
                    var outerSurfPt = planet.GetClosestSurfacePointGlobal(ref pCopy);
                    bool isUnderground = Vector3D.Dot(shipCenter - outerSurfPt, planetUp) < -2.0;

                    double minGroundAlt = double.MaxValue;
                    if (isUnderground)
                    {
                        // Dentro de un túnel o búnker excavado: medir distancia al suelo real con LiDAR/Raycast
                        Vector3D floorHit = CastLidarRay(grid, cameras, shipCenter, -planetUp, 150.0, out _);
                        if (floorHit != Vector3D.Zero)
                            minGroundAlt = Vector3D.Distance(shipCenter, floorHit);
                    }
                    else
                    {
                        Vector3D horizVel = safeVel - Vector3D.Dot(safeVel, planetUp) * planetUp;
                        Vector3D[] groundProbes = horizVel.LengthSquared() > 4.0
                            ? new[]
                            {
                                shipCenter,
                                shipCenter + Vector3D.Normalize(horizVel) * 35.0,
                                shipCenter + Vector3D.Normalize(horizVel) * 80.0
                            }
                            : new[] { shipCenter };

                        foreach (var pt in groundProbes)
                        {
                            var ptCopy = pt;
                            var surfPt = planet.GetClosestSurfacePointGlobal(ref ptCopy);
                            double alt = Vector3D.Distance(pt, surfPt);
                            if (alt < minGroundAlt) minGroundAlt = alt;
                        }
                    }

                    double groundFloorMargin = (mode == "DOCK_SERVO")
                        ? (shipHalfExtent * 0.6)
                        : (shipHalfExtent + (0.6 + speedFactor * 13.5));

                    if (minGroundAlt < double.MaxValue)
                    {
                        double freeVertDist = Math.Max(0.0, minGroundAlt - groundFloorMargin);
                        double maxAllowedDown = Math.Sqrt(2.0 * safeVertBrake * freeVertDist);

                        double currentDownSpeed = Math.Max(desiredDownSpeed, -Vector3D.Dot(curVel, planetUp));
                        if (desiredDownSpeed > maxAllowedDown || currentDownSpeed > maxAllowedDown)
                        {
                            double curDown = -Vector3D.Dot(safeVel, planetUp);
                            if (curDown > maxAllowedDown)
                                safeVel += planetUp * (curDown - maxAllowedDown);
                        }

                        if (minGroundAlt < groundFloorMargin)
                        {
                            double pushUp = MathHelper.Clamp((groundFloorMargin - minGroundAlt) * 3.0, 1.0, 25.0);
                            safeVel += planetUp * pushUp;
                        }
                    }
                }
            }

            // En LAND: vigilar paredes laterales horizontales con el margen proporcional a la velocidad
            if (isLanding)
            {
                Vector3D[] horizDirs = { ctrl.WorldMatrix.Forward, ctrl.WorldMatrix.Backward, ctrl.WorldMatrix.Left, ctrl.WorldMatrix.Right };
                double sideMargin = shipHalfExtent + (0.8 + speedFactor * 8.0);
                foreach (var hDir in horizDirs)
                {
                    Vector3D hitPt = CastLidarRay(grid, cameras, shipCenter, hDir, sideMargin + 15.0, out _);
                    if (hitPt == Vector3D.Zero) continue;
                    double d = Vector3D.Distance(shipCenter, hitPt);
                    if (d < sideMargin)
                    {
                        Vector3D away = (shipCenter - hitPt) / Math.Max(0.01, d);
                        away -= Vector3D.Dot(away, planetUp) * planetUp;
                        if (away.LengthSquared() > 0.01)
                        {
                            away.Normalize();
                            safeVel += away * MathHelper.Clamp((sideMargin - d) * 2.0, 0.5, 8.0);
                        }
                    }
                }
                return safeVel;
            }

            // === 2. LIDAR MULTI-BORDE + DETECTOR DE PILARES Y TORRETAS ===
            Vector3D moveDir = safeVel.LengthSquared() > 0.25 ? Vector3D.Normalize(safeVel) : ctrl.WorldMatrix.Forward;
            Vector3D rightAxis = Vector3D.Cross(moveDir, planetUp);
            if (rightAxis.LengthSquared() < 0.01) rightAxis = ctrl.WorldMatrix.Right;
            else rightAxis.Normalize();
            Vector3D upAxis = Vector3D.Cross(rightAxis, moveDir);
            upAxis.Normalize();

            double ComputeRangeForDir(Vector3D dir)
            {
                double speedAlong = Math.Max(0.0, Math.Max(Vector3D.Dot(curVel, dir), Vector3D.Dot(desiredVel, dir)));
                if (speedAlong < 0.5) return minMargin + 4.0;
                double aBrake = GetDirectionalBrakeAccel(blocks, mass, grav, dir) * 0.55;
                double dBrake = (speedAlong * speedAlong) / (2.0 * Math.Max(0.25, aBrake));
                return MathHelper.Clamp(minMargin + dBrake * 1.3 + speedAlong * 0.7, minMargin + 4.0, 5000.0);
            }

            double forwardScanDist = ComputeRangeForDir(moveDir);
            double upScanDist      = ComputeRangeForDir(planetUp);
            double leftScanDist    = ComputeRangeForDir(-rightAxis);
            double rightScanDist   = ComputeRangeForDir(rightAxis);

            double clearanceUp = upScanDist;
            double clearanceLeft = leftScanDist;
            double clearanceRight = rightScanDist;

            void EvaluateObstaclePoint(Vector3D hitPt, long hitId, bool isCeilingRay = false, bool isLeftRay = false, bool isRightRay = false)
            {
                if (mode == "DOCK_SERVO" && flightState != null && hitId == flightState.TargetGridId)
                {
                    if (isFinalDockInsert) return;
                    if (Vector3D.Distance(hitPt, flightState.FinalTargetPos) < shipHalfExtent + 5.0) return;
                }

                double dist = Vector3D.Distance(shipCenter, hitPt);
                if (isCeilingRay) clearanceUp = Math.Min(clearanceUp, dist);
                if (isLeftRay)    clearanceLeft = Math.Min(clearanceLeft, dist);
                if (isRightRay)   clearanceRight = Math.Min(clearanceRight, dist);

                Vector3D awayNormal = (shipCenter - hitPt) / Math.Max(0.01, dist);
                double closingSpeed = -Vector3D.Dot(safeVel, awayNormal);

                if (closingSpeed > 0)
                {
                    double dirBrakeAccel = Math.Max(0.25, GetDirectionalBrakeAccel(blocks, mass, grav, -awayNormal) * 0.55);
                    double freeDist = Math.Max(0.0, dist - minMargin);
                    double maxAllowedSpeed = Math.Sqrt(2.0 * dirBrakeAccel * freeDist);

                    if (closingSpeed > maxAllowedSpeed)
                    {
                        double excess = closingSpeed - maxAllowedSpeed;
                        safeVel += awayNormal * excess;

                        if (!isCeilingRay && !isLeftRay && !isRightRay && !isFinalDockInsert)
                        {
                            double detourSpeed = Math.Min(excess * 1.15 + 6.0, 28.0);
                            if (clearanceUp > minMargin + 8.0)
                                safeVel += planetUp * detourSpeed;
                            else if (clearanceRight > clearanceLeft && clearanceRight > minMargin + 4.0)
                                safeVel += rightAxis * detourSpeed;
                            else if (clearanceLeft > minMargin + 4.0)
                                safeVel -= rightAxis * detourSpeed;
                        }
                    }
                }

                if (dist < minMargin)
                {
                    double push = MathHelper.Clamp((minMargin - dist) * 3.0, 0.8, 22.0);
                    safeVel += awayNormal * push;
                }
            }

            void ProcessLidarFromOrigin(Vector3D rayOrigin, Vector3D rayDir, double range, bool isCeilingRay = false, bool isLeftRay = false, bool isRightRay = false)
            {
                Vector3D hitPt = CastLidarRay(grid, cameras, rayOrigin, rayDir, range, out long hitId);
                if (hitPt != Vector3D.Zero)
                    EvaluateObstaclePoint(hitPt, hitId, isCeilingRay, isLeftRay, isRightRay);
            }

            ProcessLidarFromOrigin(shipCenter, planetUp, Math.Min(upScanDist, 140.0), isCeilingRay: true);
            ProcessLidarFromOrigin(shipCenter, -rightAxis, Math.Min(leftScanDist, 140.0), isLeftRay: true);
            ProcessLidarFromOrigin(shipCenter, rightAxis, Math.Min(rightScanDist, 140.0), isRightRay: true);

            double hullSpan = shipHalfExtent * 0.75;
            Vector3D[] hullOrigins =
            {
                shipCenter,
                shipCenter - upAxis * hullSpan,
                shipCenter + upAxis * hullSpan,
                shipCenter - rightAxis * hullSpan,
                shipCenter + rightAxis * hullSpan
            };

            foreach (var orig in hullOrigins)
                ProcessLidarFromOrigin(orig, moveDir, forwardScanDist);

            ProcessLidarFromOrigin(shipCenter, Vector3D.Normalize(moveDir - upAxis * 0.25), forwardScanDist * 0.85);
            ProcessLidarFromOrigin(shipCenter, Vector3D.Normalize(moveDir + upAxis * 0.25), forwardScanDist * 0.85);
            ProcessLidarFromOrigin(shipCenter, Vector3D.Normalize(moveDir - rightAxis * 0.22), forwardScanDist * 0.85);
            ProcessLidarFromOrigin(shipCenter, Vector3D.Normalize(moveDir + rightAxis * 0.22), forwardScanDist * 0.85);

            if (!isFinalDockInsert)
            {
                double blockCheckRadius = Math.Min(forwardScanDist, 120.0);
                var localSphere = new BoundingSphereD(shipCenter, blockCheckRadius);
                var localEnts = new List<VRage.Game.Entity.MyEntity>();
                MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref localSphere, localEnts);
                foreach (var ent in localEnts)
                {
                    if (!(ent is MyCubeGrid otherGrid) || otherGrid == grid) continue;
                    if (MyCubeGridGroups.Static?.Mechanical?.GetGroup(grid)?.Nodes.Any(n => n.NodeData == otherGrid) == true)
                        continue;

                    foreach (var blk in otherGrid.GetFatBlocks<MyCubeBlock>())
                    {
                        var bBox = blk.PositionComp.WorldAABB;
                        if (blk is Sandbox.ModAPI.IMyUserControllableGun)
                            bBox = bBox.Inflate(1.5);

                        Vector3D closestPt = Vector3D.Clamp(shipCenter, bBox.Min, bBox.Max);
                        if (Vector3D.DistanceSquared(shipCenter, closestPt) > blockCheckRadius * blockCheckRadius)
                            continue;
                        EvaluateObstaclePoint(closestPt, otherGrid.EntityId);
                    }
                }
            }

            return safeVel;
        }

        // === CAPA BASE 3: CONTROLADOR SERVO PID DE EMPUJE (60 HZ) ===
        private void ApplyServoThrust60Hz(MyCubeGrid grid, Sandbox.ModAPI.IMyShipController ctrl, List<MyCubeBlock> blocks, Vector3D desiredVel, Vector3D grav, ref Vector3D integralErr)
        {
            Vector3D safeDesiredVel = ComputeSafeVelocity60Hz(grid, ctrl, blocks, desiredVel, grav, _activeNativeFlight);

            Vector3D curVel = grid.Physics != null ? (Vector3D)grid.Physics.LinearVelocity : Vector3D.Zero;
            Vector3D velError = safeDesiredVel - curVel;

            if (Vector3D.Dot(velError, integralErr) < 0)
                integralErr *= 0.2;

            integralErr += velError * (1.0 / 60.0);
            if (integralErr.Length() > 2.5)
                integralErr = Vector3D.Normalize(integralErr) * 2.5;

            Vector3D reqAccel = (velError * 3.0) + (integralErr * 1.5) - grav;
            double mass = Math.Max(500.0, grid.Physics?.Mass ?? 1000.0);
            Vector3D reqForceN = reqAccel * mass;

            foreach (var c in blocks.OfType<Sandbox.ModAPI.IMyShipController>().Where(c => c.IsFunctional))
                c.DampenersOverride = false;

            var thrusters = blocks.OfType<Sandbox.ModAPI.IMyThrust>().Where(t => t.IsFunctional).ToList();
            foreach (var t in thrusters)
            {
                if (!t.Enabled) t.Enabled = true;
                Vector3D pushDir = t.WorldMatrix.Backward;
                double fAlong = Vector3D.Dot(reqForceN, pushDir);
                if (fAlong > 1.0 && t.MaxEffectiveThrust > 1.0)
                {
                    double totalCap = 0.0;
                    foreach (var t2 in thrusters)
                    {
                        double d2 = Vector3D.Dot(t2.WorldMatrix.Backward, pushDir);
                        if (d2 > 0.7) totalCap += t2.MaxEffectiveThrust * d2;
                    }
                    float pct = (float)MathHelper.Clamp(fAlong / Math.Max(1.0, totalCap), 0.002, 1.0);
                    t.ThrustOverridePercentage = pct;
                }
                else
                {
                    t.ThrustOverride = 1f;
                }
            }
        }

        // === BUCLE PRINCIPAL UNIFICADO A 60 HZ ===
        private void ProcessNativeAiFlightMonitor()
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

            // 2. NAVEGACIÓN Y PATRULLA POR WAYPOINTS (NAVIGATE / PATROL) — GUIADO POR LIDAR
            if (mode == "NAVIGATE" || mode == "PATROL")
            {
                var route = _activeNativeFlight.RouteQueue;
                if (route == null || route.Count == 0)
                {
                    _activeNativeFlight = null;
                    StopNativeAi(grid);
                    return;
                }

                if (_activeNativeFlight.RouteIndex >= route.Count)
                {
                    if (_activeNativeFlight.LoopRoute)
                    {
                        _activeNativeFlight.RouteIndex = 0;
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

                Vector3D shipPos = ctrl.GetPosition();
                Vector3D planetUp = hasGrav ? (-(Vector3D)grav / gravMag) : ctrl.WorldMatrix.Up;
                Vector3D wpPos = route[_activeNativeFlight.RouteIndex].Coords;
                bool isFinalWp = !_activeNativeFlight.LoopRoute && (_activeNativeFlight.RouteIndex == route.Count - 1);

                Vector3D toWp = wpPos - shipPos;
                Vector3D horizToWp = toWp - Vector3D.Dot(toWp, planetUp) * planetUp;
                double distToWp = toWp.Length();
                double horizDist = horizToWp.Length();

                ApplyHorizonLeveling60Hz(grid, ctrl, blocks, grav, horizDist > 10.0 ? (Vector3D?)horizToWp : null);

                // Waypoints intermedios avanzan por proximidad horizontal (permite trepar acantilados o cruzar cuevas libremente)

                double finalReach = Math.Max(5.0, shipHalfExtent * 0.5);
                double passReach  = Math.Max(25.0, shipHalfExtent * 1.5);
                bool reachedWp = isFinalWp ? (distToWp <= finalReach) : (horizDist <= passReach);
                if (reachedWp)
                {
                    _activeNativeFlight.RouteIndex++;
                    return;
                }

                double maxSpd = _activeNativeFlight.MaxCruiseSpeed;
                double targetSpd = isFinalWp
                    ? MathHelper.Clamp(Math.Sqrt(2.0 * 4.5 * distToWp), 1.5, maxSpd)
                    : MathHelper.Clamp(distToWp * 0.85, 18.0, maxSpd);

                Vector3D desiredVel = (toWp / distToWp) * targetSpd;
                if (DateTime.UtcNow.Millisecond < 20)
                    Dbg($"[LiDAR60Hz] WP {_activeNativeFlight.RouteIndex + 1}/{route.Count} ({route[_activeNativeFlight.RouteIndex].Name}) dist={distToWp:0}m spd={targetSpd:0}m/s");

                ApplyServoThrust60Hz(grid, ctrl, blocks, desiredVel, grav, ref _activeNativeFlight.IntegralVelError);
                return;
            }

            // 3. DESPLAZAMIENTO RELATIVO CON PERFIL PARABÓLICO (HASTA 100 M/S)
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
                    // Aceleración de frenado real en la dirección del movimiento (margen 0.65 por inercia de motores)
                    double brakeAccel = Math.Max(1.0, GetDirectionalBrakeAccel(blocks, mass, grav, dir) * 0.65);
                    double parabolicSpeed = Math.Sqrt(2.0 * brakeAccel * dist);
                    double targetSpd = MathHelper.Clamp(parabolicSpeed, 0.25, 100.0);
                    desiredVel = dir * targetSpd;
                }

                ApplyServoThrust60Hz(grid, ctrl, blocks, desiredVel, grav, ref _activeNativeFlight.IntegralVelError);
                return;
            }

            // 4. ATERRIZAJE PARABÓLICO + ANTI-DESLIZAMIENTO (LAND)
            if (mode == "LAND")
            {
                ApplyHorizonLeveling60Hz(grid, ctrl, blocks, grav);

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

                Vector3D downDir = hasGrav ? ((Vector3D)grav / gravMag) : ctrl.WorldMatrix.Down;
                double surfAlt = 99.0;
                if (hasGrav)
                {
                    var planet = MyGamePruningStructure.GetClosestPlanet(grid.WorldMatrix.Translation);
                    if (planet != null)
                    {
                        var shipPos = grid.WorldMatrix.Translation;
                        var surfPt = planet.GetClosestSurfacePointGlobal(ref shipPos);
                        surfAlt = Vector3D.Distance(shipPos, surfPt);
                    }
                }

                Vector3D curVel = grid.Physics != null ? (Vector3D)grid.Physics.LinearVelocity : Vector3D.Zero;
                double vertSpeed = Vector3D.Dot(curVel, downDir);
                double horizSpeed = (curVel - downDir * vertSpeed).Length();
                double landedAltThreshold = shipHalfExtent + 1.5;

                if ((DateTime.UtcNow - _activeNativeFlight.StartedUtc).TotalSeconds > 1.0 &&
                    (!hasGrav || (surfAlt <= landedAltThreshold && Math.Abs(vertSpeed) < 0.35)))
                {
                    _activeNativeFlight = null;
                    StopNativeAi(grid);
                    OnNativeFlightCompleted(grid, horizSpeed > 0.6
                        ? "Aterrizaje detenido sobre ladera inclinada; amortiguadores activados."
                        : "Aterrizaje completado. Nave posada y estabilizada.");
                    return;
                }

                double mass = Math.Max(500.0, grid.Physics?.Mass ?? 1000.0);
                double upThrustN = 0.0;
                Vector3D upDir = -downDir;
                foreach (var t in blocks.OfType<Sandbox.ModAPI.IMyThrust>().Where(t => t.IsFunctional))
                {
                    double align = Vector3D.Dot(t.WorldMatrix.Backward, upDir);
                    if (align > 0.3) upThrustN += t.MaxEffectiveThrust * align;
                }
                double maxBrakeAccel = Math.Max(1.0, ((upThrustN / mass) - gravMag) * 0.65);
                double safeH = Math.Max(0.0, surfAlt - landedAltThreshold);
                double descSpeed = MathHelper.Clamp(Math.Sqrt(2.0 * maxBrakeAccel * safeH), 1.5, 90.0);

                ApplyServoThrust60Hz(grid, ctrl, blocks, downDir * descSpeed, grav, ref _activeNativeFlight.IntegralVelError);
                return;
            }

            // 5. ACOPLAMIENTO SERVO UNIVERSAL DE 3 ETAPAS (DOCK_SERVO)
            if (mode == "DOCK_SERVO")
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
                Vector3D planetUp = hasGrav ? (-(Vector3D)grav / gravMag) : ctrl.WorldMatrix.Up;
                Vector3D destFace = GetConnectorTipPosition(targetConn) - (hasGrav ? planetUp * 1.0 : Vector3D.Zero);
                _activeNativeFlight.FinalTargetPos = destFace;

                // 1. Selección inteligente del conector propio compatible y mejor orientado
                bool destIsLarge = targetConn.CubeGrid.GridSizeEnum == VRage.Game.MyCubeSize.Large;
                var myConn = blocks.OfType<Sandbox.ModAPI.IMyShipConnector>()
                    .Where(c => c.IsFunctional)
                    .Where(c =>
                    {
                        if (!destIsLarge) return true;
                        string sub = c.BlockDefinition.SubtypeName ?? "";
                        return c.CubeGrid.GridSizeEnum == VRage.Game.MyCubeSize.Large ||
                               sub.IndexOf("ConnectorSmall", StringComparison.OrdinalIgnoreCase) < 0;
                    })
                    .OrderByDescending(c => (c.Status == MyShipConnectorStatus.Connected && c.OtherConnector?.EntityId == targetConn.EntityId) ? 3 :
                                            c.Status == MyShipConnectorStatus.Connectable ? 2 : 0)
                    .ThenByDescending(c => Vector3D.Dot(c.WorldMatrix.Forward, wantConnFwd))
                    .ThenBy(c => Vector3D.DistanceSquared(c.WorldMatrix.Translation, destFace))
                    .FirstOrDefault();

                if (myConn == null)
                {
                    string dockLabel = _activeNativeFlight.Label;
                    _activeNativeFlight = null;
                    StopNativeAi(grid);
                    AbortChainWithExplanation($"Acoplamiento con '{dockLabel}'", "No hay ningún conector compatible operativo en la nave.");
                    return;
                }

                // 2. Separación previa con corte magnético si venimos de estar acoplados a otro conector
                if (_activeNativeFlight.UndockRetreatPos.HasValue)
                {
                    myConn.Enabled = false;
                    ApplyHorizonLeveling60Hz(grid, ctrl, blocks, grav);
                    Vector3D toRetreat = _activeNativeFlight.UndockRetreatPos.Value - ctrl.GetPosition();
                    double dRetreat = toRetreat.Length();
                    if (dRetreat <= 1.0)
                    {
                        myConn.Enabled = true;
                        _activeNativeFlight.UndockRetreatPos = null;
                        _activeNativeFlight.IntegralVelError = Vector3D.Zero;
                    }
                    else
                    {
                        Vector3D retreatVel = (toRetreat / dRetreat) * MathHelper.Clamp(dRetreat * 0.9, 0.8, 4.0);
                        ApplyServoThrust60Hz(grid, ctrl, blocks, retreatVel, grav, ref _activeNativeFlight.IntegralVelError);
                    }
                    return;
                }

                if (!myConn.Enabled) myConn.Enabled = true;

                Vector3D myFace = GetConnectorTipPosition(myConn);
                double distToDestRing = Vector3D.Distance(myFace, destFace);

                // Confirmar acople solo con el conector DESTINO
                if (myConn.Status == MyShipConnectorStatus.Connected &&
                    myConn.OtherConnector != null &&
                    myConn.OtherConnector.EntityId == targetConn.EntityId)
                {
                    string dockLabel = _activeNativeFlight.Label;
                    _activeNativeFlight = null;
                    StopNativeAi(grid);
                    OnNativeFlightCompleted(grid, $"Acoplamiento completado con '{dockLabel}'.");
                    return;
                }

                if (distToDestRing < 2.2 && (myConn.Status == MyShipConnectorStatus.Connectable || targetConn.Status == MyShipConnectorStatus.Connectable))
                {
                    myConn.Connect();
                    if (myConn.Status == MyShipConnectorStatus.Connected)
                    {
                        string dockLabel = _activeNativeFlight.Label;
                        _activeNativeFlight = null;
                        StopNativeAi(grid);
                        OnNativeFlightCompleted(grid, $"Acoplamiento completado con '{dockLabel}'.");
                        return;
                    }
                }

                if ((DateTime.UtcNow - _activeNativeFlight.StartedUtc).TotalSeconds > 50.0)
                {
                    string dockLabel = _activeNativeFlight.Label;
                    _activeNativeFlight = null;
                    StopNativeAi(grid);
                    AbortChainWithExplanation($"Acoplamiento con '{dockLabel}'", "Tiempo de espera agotado durante la alineación final.");
                    return;
                }

                // 3. Orientación
                Vector3D curConnFwd = myConn.WorldMatrix.Forward;
                Vector3D rotError = Vector3D.Dot(curConnFwd, wantConnFwd) < -0.80
                    ? (Math.Abs(Vector3D.Dot(wantConnFwd, planetUp)) >= 0.7 ? ctrl.WorldMatrix.Right : planetUp)
                    : Vector3D.Cross(curConnFwd, wantConnFwd);

                if (hasGrav)
                {
                    if (Math.Abs(Vector3D.Dot(wantConnFwd, planetUp)) < 0.7)
                        rotError += Vector3D.Cross(ctrl.WorldMatrix.Up, planetUp) * 1.5;
                }
                else
                {
                    rotError += Vector3D.Cross(myConn.WorldMatrix.Up, targetConn.WorldMatrix.Up) * 1.0;
                }

                double rotErrMag = rotError.Length();
                Vector3D angVel = grid.Physics != null ? (Vector3D)grid.Physics.AngularVelocity : Vector3D.Zero;
                Vector3D targetRot = (rotError * 3.5) - (angVel * 1.8);

                foreach (var g in blocks.OfType<Sandbox.ModAPI.IMyGyro>().Where(g => g.IsWorking))
                {
                    g.GyroOverride = true;
                    g.Pitch = (float)MathHelper.Clamp(Vector3D.Dot(targetRot, g.WorldMatrix.Left),    -1.2, 1.2);
                    g.Yaw   = (float)MathHelper.Clamp(Vector3D.Dot(targetRot, g.WorldMatrix.Down),    -1.2, 1.2);
                    g.Roll  = (float)MathHelper.Clamp(Vector3D.Dot(targetRot, g.WorldMatrix.Forward), -1.2, 1.2);
                }

                // 4. Geometría axial y rodeo escalado al tamaño de la nave
                Vector3D fromDestFace = myFace - destFace;
                double axialDist = Vector3D.Dot(fromDestFace, destFwd);
                Vector3D lateralVec = fromDestFace - (destFwd * axialDist);
                double lateralErr = lateralVec.Length();

                double standoffFront = Math.Max(3.5, shipHalfExtent * 0.4 + 2.0);
                double detourHeight  = Math.Max(16.0, shipHalfExtent * 1.4 + 8.0);

                if (_activeNativeFlight.ServoStage == 0 && rotErrMag < 0.04 && angVel.Length() < 0.05)
                {
                    _activeNativeFlight.ServoStage = 1;
                    _activeNativeFlight.IntegralVelError = Vector3D.Zero;
                }
                else if (_activeNativeFlight.ServoStage == 1 && lateralErr < 0.25 && Math.Abs(axialDist - standoffFront) < 0.50)
                {
                    _activeNativeFlight.ServoStage = 2;
                }
                else if (_activeNativeFlight.ServoStage == 2 && lateralErr > 0.45)
                {
                    _activeNativeFlight.ServoStage = 1;
                }

                if (_activeNativeFlight.ServoStage == 0)
                {
                    ReleaseManualFlightOverrides(blocks, true);
                    foreach (var g in blocks.OfType<Sandbox.ModAPI.IMyGyro>().Where(g => g.IsWorking))
                    {
                        g.GyroOverride = true;
                        g.Pitch = (float)MathHelper.Clamp(Vector3D.Dot(targetRot, g.WorldMatrix.Left),    -1.2, 1.2);
                        g.Yaw   = (float)MathHelper.Clamp(Vector3D.Dot(targetRot, g.WorldMatrix.Down),    -1.2, 1.2);
                        g.Roll  = (float)MathHelper.Clamp(Vector3D.Dot(targetRot, g.WorldMatrix.Forward), -1.2, 1.2);
                    }
                    return;
                }

                Vector3D goalPos;
                if (_activeNativeFlight.ServoStage == 1)
                {
                    goalPos = (axialDist < -0.5)
                        ? destFace + (destFwd * (standoffFront + 5.0)) + (planetUp * detourHeight)
                        : destFace + (destFwd * standoffFront);
                }
                else
                {
                    goalPos = destFace;
                }

                // 5. Sincronización de velocidad si la grilla destino está en movimiento
                Vector3D targetGridVel = targetGrid.Physics != null ? (Vector3D)targetGrid.Physics.LinearVelocity : Vector3D.Zero;
                Vector3D toGoal = goalPos - myFace;
                double distToGoal = toGoal.Length();
                double maxSpd = (_activeNativeFlight.ServoStage == 1)
                    ? MathHelper.Clamp(distToGoal * 0.75, 0.3, 12.0)
                    : 1.0;
                Vector3D desiredVel = distToGoal > 0.01
                    ? (toGoal / distToGoal) * MathHelper.Clamp(distToGoal * 0.9, 0.25, maxSpd)
                    : Vector3D.Zero;

                ApplyServoThrust60Hz(grid, ctrl, blocks, targetGridVel + desiredVel, grav, ref _activeNativeFlight.IntegralVelError);
                return;
            }

            // 6. POSICIONAMIENTO ESTACIONARIO DE SOLDADURA / MOLIENDA (WORK_HOVER)
            if (mode == "WORK_HOVER")
            {
                ApplyHorizonLeveling60Hz(grid, ctrl, blocks, grav);
                Vector3D toWork = _activeNativeFlight.FinalTargetPos - ctrl.GetPosition();
                double dWork = toWork.Length();
                Vector3D desiredVel = dWork > 0.15
                    ? (toWork / dWork) * MathHelper.Clamp(dWork * 0.8, 0.3, 4.0)
                    : Vector3D.Zero;

                ApplyServoThrust60Hz(grid, ctrl, blocks, desiredVel, grav, ref _activeNativeFlight.IntegralVelError);

                bool inRange = dWork <= 4.5;
                if (_activeNativeFlight.IsWeldWork)
                {
                    foreach (var w in blocks.OfType<Sandbox.ModAPI.IMyShipWelder>().Where(w => w.IsFunctional))
                        w.Enabled = inRange;
                }
                else
                {
                    foreach (var g in blocks.OfType<Sandbox.ModAPI.IMyShipGrinder>().Where(g => g.IsFunctional))
                        g.Enabled = inRange;
                }
                return;
            }

            // 7. SEGUIMIENTO DE ENTIDADES EN TIEMPO REAL (FOLLOW_ENTITY)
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
                return;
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

            _activeNativeFlight = null;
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
            _activeNativeFlight = null;
            if (grid == null) return;
            var blocks = GetConstructBlocks(grid).ToList();
            ConfigureAiClusterExclusivity(blocks, AiRoleMode.Idle);
            ReleaseManualFlightOverrides(blocks, true);

            foreach (var w in blocks.OfType<Sandbox.ModAPI.IMyShipWelder>()) w.Enabled = false;
            foreach (var g in blocks.OfType<Sandbox.ModAPI.IMyShipGrinder>()) g.Enabled = false;
        }
    }
}
