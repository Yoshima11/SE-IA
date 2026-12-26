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
            Waypoint,
            Patrol,
            Escort,
            CombatAttack,
            CombatDefend
        }

        private sealed class ActiveNativeFlight
        {
            public long GridId;
            public string GridName;
            public string Mode; // "NAVIGATE", "MOVE_REL", "LEVEL", "LAND", "DOCK_SERVO", "WORK_HOVER"
            public string Label;
            public Vector3D FinalTargetPos;
            public DateTime StartedUtc;
            public long TargetGridId;
            public long TargetConnectorId;
            public int ServoStage; // DOCK_SERVO: 0=Orientar, 1=Centrar(3.5m), 2=Inserción
            public Vector3D IntegralVelError;
            public bool IsWeldWork; // WORK_HOVER: true=Weld, false=Grind
        }

        private ActiveNativeFlight _activeNativeFlight;

        private readonly struct NativeAiCluster
        {
            public readonly Sandbox.ModAPI.IMyFlightMovementBlock Flight;
            public readonly Sandbox.ModAPI.IMyPathRecorderBlock Recorder;
            public readonly Sandbox.ModAPI.IMyBasicMissionBlock Basic;
            public readonly Sandbox.ModAPI.IMyOffensiveCombatBlock Offensive;
            public readonly Sandbox.ModAPI.IMyDefensiveCombatBlock Defensive;

            public NativeAiCluster(List<MyCubeBlock> blocks)
            {
                Flight    = blocks.OfType<Sandbox.ModAPI.IMyFlightMovementBlock>().FirstOrDefault(b => b.IsFunctional);
                Recorder  = blocks.OfType<Sandbox.ModAPI.IMyPathRecorderBlock>().FirstOrDefault(b => b.IsFunctional);
                Basic     = blocks.OfType<Sandbox.ModAPI.IMyBasicMissionBlock>().FirstOrDefault(b => b.IsFunctional);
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
                if (rec.GetProperty("ActivateBehavior") != null)
                    rec.SetValueBool("ActivateBehavior", false);
                rec.Enabled = false;
            }

            foreach (var b in blocks.OfType<Sandbox.ModAPI.IMyBasicMissionBlock>())
            {
                if (b.GetProperty("ActivateBehavior") != null)
                    b.SetValueBool("ActivateBehavior", false);
                b.Enabled = false;
            }

            foreach (var off in blocks.OfType<Sandbox.ModAPI.IMyOffensiveCombatBlock>())
            {
                if (off.GetProperty("ActivateBehavior") != null)
                    off.SetValueBool("ActivateBehavior", false);
                off.Enabled = false;
            }

            foreach (var def in blocks.OfType<Sandbox.ModAPI.IMyDefensiveCombatBlock>())
            {
                if (def.GetProperty("ActivateBehavior") != null)
                    def.SetValueBool("ActivateBehavior", false);
                def.Enabled = false;
            }

            if (mode == AiRoleMode.Idle)
            {
                foreach (var fl in blocks.OfType<Sandbox.ModAPI.IMyFlightMovementBlock>())
                {
                    if (fl.GetProperty("ActivateBehavior") != null)
                        fl.SetValueBool("ActivateBehavior", false);
                    fl.Enabled = false;
                }
                return;
            }

            foreach (var ctrl in blocks.OfType<Sandbox.ModAPI.IMyShipController>().Where(c => c.IsFunctional))
                ctrl.DampenersOverride = true;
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
        }

        private static List<MyWaypointInfo> BuildSafePlanetPath(Vector3D startPos, Vector3D endPos, string finalLabel, double clearanceMeters)
        {
            var route = new List<MyWaypointInfo>();
            var grav = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(startPos);
            double dist = Vector3D.Distance(startPos, endPos);

            if (grav.LengthSquared() < 0.01 || dist <= 180.0)
            {
                route.Add(new MyWaypointInfo(finalLabel, endPos));
                return route;
            }

            var planet = MyGamePruningStructure.GetClosestPlanet(startPos);
            if (planet == null)
            {
                var up = -Vector3D.Normalize(grav);
                route.Add(new MyWaypointInfo("ClimbPoint", startPos + up * Math.Max(100.0, clearanceMeters)));
                route.Add(new MyWaypointInfo(finalLabel, endPos));
                return route;
            }

            Vector3D planetCenter = planet.PositionComp.GetPosition();
            int samples = Math.Max(4, Math.Min(40, (int)Math.Ceiling(dist / 250.0)));

            double maxSafeRadius = 0.0;
            for (int i = 0; i <= samples; i++)
            {
                double t = (double)i / samples;
                Vector3D samplePt = Vector3D.Lerp(startPos, endPos, t);
                Vector3D surfPt = planet.GetClosestSurfacePointGlobal(ref samplePt);
                double rSurf = Vector3D.Distance(planetCenter, surfPt);
                double reqRadius = rSurf + clearanceMeters;
                if (reqRadius > maxSafeRadius)
                    maxSafeRadius = reqRadius;
            }

            Vector3D startDir = Vector3D.Normalize(startPos - planetCenter);
            Vector3D climbPos = planetCenter + startDir * Math.Max(Vector3D.Distance(planetCenter, startPos) + 80.0, maxSafeRadius);
            route.Add(new MyWaypointInfo("ClimbSafe", climbPos));

            if (dist > 500.0)
            {
                int cruiseSteps = Math.Max(1, Math.Min(6, (int)(dist / 600.0)));
                for (int s = 1; s < cruiseSteps; s++)
                {
                    double t = (double)s / cruiseSteps;
                    Vector3D lerpPt = Vector3D.Lerp(startPos, endPos, t);
                    Vector3D radialDir = Vector3D.Normalize(lerpPt - planetCenter);
                    Vector3D cruisePt = planetCenter + radialDir * maxSafeRadius;
                    route.Add(new MyWaypointInfo($"Cruise_{s}", cruisePt));
                }
            }

            Vector3D endDir = Vector3D.Normalize(endPos - planetCenter);
            double endRadius = Vector3D.Distance(planetCenter, endPos);
            if (maxSafeRadius > endRadius + 60.0)
            {
                Vector3D overTarget = planetCenter + endDir * maxSafeRadius;
                route.Add(new MyWaypointInfo("ApproachOverTarget", overTarget));
            }

            route.Add(new MyWaypointInfo(finalLabel, endPos));
            return route;
        }

        // === 1. MACRO-VUELO NATIVO (NAVIGATE / PATROL) ===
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
            string flightModeTag = "NAVIGATE")
        {
            error = "";
            if (grid == null) { error = "Grilla no válida"; return false; }

            var blocks = GetConstructBlocks(grid).ToList();
            var ai = new NativeAiCluster(blocks);

            if (ai.Flight == null || ai.Recorder == null)
            {
                error = "Se requieren los bloques 'AI Flight (Move)' y 'AI Recorder (Task)' operativos en la nave";
                return false;
            }

            ReleaseManualFlightOverrides(blocks, true);
            ConfigureAiClusterExclusivity(blocks, loopPatrol ? AiRoleMode.Patrol : AiRoleMode.Waypoint);
            PrepareShipForFlight(blocks);

            ai.Flight.Enabled = true;
            ai.Flight.SpeedLimit = MathHelper.Clamp(speedLimit, 1f, 100f);
            ai.Flight.CollisionAvoidance = collisionAvoidance;
            ai.Flight.PrecisionMode = precisionMode;
            ai.Flight.AlignToPGravity = true;
            if (ai.Flight.GetProperty("MinimalMinAltitude") != null)
                ai.Flight.SetValueFloat("MinimalMinAltitude", 0f);

            float safeMinAlt = minAltitude > 0f ? Math.Max(minAltitude, 150f) : 200f;
            List<MyWaypointInfo> waypointsToLoad = customWaypoints != null
                ? customWaypoints.ToList()
                : (!loopPatrol && collisionAvoidance && !precisionMode
                    ? BuildSafePlanetPath(grid.WorldMatrix.Translation, worldTarget, label, safeMinAlt)
                    : new List<MyWaypointInfo> { new MyWaypointInfo(label, worldTarget) });

            var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            ai.Recorder.Enabled = true;

            if (ai.Recorder.Components != null)
            {
                foreach (var comp in ai.Recorder.Components)
                {
                    var cType = comp.GetType();
                    if (!cType.Name.Contains("PathRecorder")) continue;

                    cType.GetMethod("StopPlay", flags)?.Invoke(comp, null);
                    cType.GetMethod("ClearWaypoints", flags)?.Invoke(comp, null);

                    bool added = false;
                    var listMembers = cType.GetMembers(flags)
                        .Where(mem => mem.Name.IndexOf("waypoint", StringComparison.OrdinalIgnoreCase) >= 0);

                    foreach (var mem in listMembers)
                    {
                        object val = (mem as PropertyInfo)?.GetValue(comp) ?? (mem as FieldInfo)?.GetValue(comp);
                        if (val is System.Collections.IList wpList)
                        {
                            var itemType = val.GetType().GetGenericArguments().FirstOrDefault();
                            if (itemType != null)
                            {
                                wpList.Clear();
                                foreach (var wp in waypointsToLoad)
                                {
                                    var obj = CreateAutopilotWaypointInstance(itemType, wp.Coords, wp.Name, wp);
                                    if (obj != null) wpList.Add(obj);
                                }
                                added = wpList.Count > 0;
                                break;
                            }
                        }
                    }

                    if (!added)
                    {
                        error = "No se pudo cargar la ruta en AI Recorder";
                        return false;
                    }

                    if (ai.Flight.GetProperty("ActivateBehavior") != null)
                        ai.Flight.SetValueBool("ActivateBehavior", true);
                    else
                        ai.Flight.ApplyAction("ActivateBehavior_On");

                    if (ai.Recorder.GetProperty("ActivateBehavior") != null)
                        ai.Recorder.SetValueBool("ActivateBehavior", true);
                    else
                        ai.Recorder.ApplyAction("ActivateBehavior_On");

                    if (ai.Recorder.GetProperty("Repeat") != null)
                        ai.Recorder.SetValueBool("Repeat", loopPatrol);
                    if (ai.Recorder.GetProperty("RepeatMode") != null)
                        ai.Recorder.SetValueBool("RepeatMode", loopPatrol);

                    cType.GetMethod("Play", flags)?.Invoke(comp, null);

                    _activeNativeFlight = loopPatrol ? null : new ActiveNativeFlight
                    {
                        GridId = grid.EntityId,
                        GridName = grid.DisplayName,
                        Mode = flightModeTag,
                        Label = label,
                        FinalTargetPos = waypointsToLoad.Last().Coords,
                        StartedUtc = DateTime.UtcNow
                    };

                    Dbg($"[NativeAI] Macro-ruta ({flightModeTag}) -> '{label}' ({waypointsToLoad.Count} waypoints)");
                    return true;
                }
            }

            error = "No se pudo acceder al componente interno de AI Recorder";
            return false;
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
                IsWeldWork = isWeldWork
            };

            Dbg($"[Servo60Hz] Iniciado modo '{mode}' -> '{label}'");
            return true;
        }

        private static bool ApplyHorizonLeveling60Hz(MyCubeGrid grid, Sandbox.ModAPI.IMyShipController ctrl, List<MyCubeBlock> blocks, Vector3D grav)
        {
            if (grav.LengthSquared() < 0.01) return true;

            Vector3D planetUp = -Vector3D.Normalize(grav);
            Vector3D curUp = ctrl.WorldMatrix.Up;
            Vector3D rotError = Vector3D.Cross(curUp, planetUp);
            Vector3D angVel = grid.Physics != null ? (Vector3D)grid.Physics.AngularVelocity : Vector3D.Zero;
            Vector3D targetRot = (rotError * 3.2) - (angVel * 1.6);

            foreach (var g in blocks.OfType<Sandbox.ModAPI.IMyGyro>().Where(g => g.IsWorking))
            {
                g.GyroOverride = true;
                g.Pitch = (float)MathHelper.Clamp(Vector3D.Dot(targetRot, g.WorldMatrix.Left),    -1.2, 1.2);
                g.Yaw   = (float)MathHelper.Clamp(Vector3D.Dot(targetRot, g.WorldMatrix.Down),    -1.2, 1.2);
                g.Roll  = (float)MathHelper.Clamp(Vector3D.Dot(targetRot, g.WorldMatrix.Forward), -1.2, 1.2);
            }

            return Vector3D.Distance(curUp, planetUp) < 0.025 && angVel.Length() < 0.04;
        }

        private static void ApplyServoThrust60Hz(MyCubeGrid grid, Sandbox.ModAPI.IMyShipController ctrl, List<MyCubeBlock> blocks, Vector3D desiredVel, Vector3D grav, ref Vector3D integralErr)
        {
            Vector3D curVel = grid.Physics != null ? (Vector3D)grid.Physics.LinearVelocity : Vector3D.Zero;
            Vector3D velError = desiredVel - curVel;

            // Si el error de velocidad invierte su dirección respecto al integral acumulado, limpiar el integral para no frenar el descenso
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

            var thrusters = blocks.OfType<Sandbox.ModAPI.IMyThrust>().Where(t => t.IsWorking).ToList();
            foreach (var t in thrusters)
            {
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
                    t.Enabled = true;
                    t.ThrustOverridePercentage = pct;
                }
                else
                {
                    t.Enabled = true;
                    t.ThrustOverride = 1f;
                }
            }
        }

        // === BUCLE PRINCIPAL A 60 HZ ===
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

            // --- A. NIVELADO HORIZONTAL (LEVEL) ---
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

            // --- B. DESPLAZAMIENTO RELATIVO PRECISO (MOVE_REL) ---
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

                Vector3D desiredVel = dist > 0.02
                    ? (toGoal / dist) * MathHelper.Clamp(dist * 0.85, 0.3, 18.0)
                    : Vector3D.Zero;
                ApplyServoThrust60Hz(grid, ctrl, blocks, desiredVel, grav, ref _activeNativeFlight.IntegralVelError);
                return;
            }

            // --- C. ATERRIZAJE PARABÓLICO + ANTI-DESLIZAMIENTO (LAND) ---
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

                if ((DateTime.UtcNow - _activeNativeFlight.StartedUtc).TotalSeconds > 1.0 &&
                    (!hasGrav || (surfAlt <= 3.5 && Math.Abs(vertSpeed) < 0.35)))
                {
                    _activeNativeFlight = null;
                    StopNativeAi(grid);
                    OnNativeFlightCompleted(grid, horizSpeed > 0.6
                        ? "Aterrizaje detenido sobre ladera inclinada; amortiguadores activados."
                        : "Aterrizaje completado. Nave posada y estabilizada.");
                    return;
                }

                // Velocidad segura según masa, potencia real hacia abajo y gravedad
                double mass = Math.Max(500.0, grid.Physics?.Mass ?? 1000.0);
                double upThrustN = 0.0;
                Vector3D upDir = -downDir;
                foreach (var t in blocks.OfType<Sandbox.ModAPI.IMyThrust>().Where(t => t.IsWorking))
                {
                    double align = Vector3D.Dot(t.WorldMatrix.Backward, upDir);
                    if (align > 0.3) upThrustN += t.MaxEffectiveThrust * align;
                }
                double maxBrakeAccel = Math.Max(1.0, ((upThrustN / mass) - gravMag) * 0.65);
                double safeH = Math.Max(0.0, surfAlt - 3.5);
                double descSpeed = MathHelper.Clamp(Math.Sqrt(2.0 * maxBrakeAccel * safeH), 1.5, 90.0);

                ApplyServoThrust60Hz(grid, ctrl, blocks, downDir * descSpeed, grav, ref _activeNativeFlight.IntegralVelError);
                return;
            }

            // --- D. ACOPLAMIENTO SERVO DE 3 ETAPAS (DOCK_SERVO) ---
            if (mode == "DOCK_SERVO")
            {
                var myConn = blocks.OfType<Sandbox.ModAPI.IMyShipConnector>()
                    .Where(c => c.IsFunctional)
                    .OrderByDescending(c => c.Status == MyShipConnectorStatus.Connected ? 2 :
                                            c.Status == MyShipConnectorStatus.Connectable ? 1 : 0)
                    .FirstOrDefault();

                var targetGrid = MyEntities.GetEntityById(_activeNativeFlight.TargetGridId) as MyCubeGrid;
                var targetConn = targetGrid?.GetFatBlocks<MyCubeBlock>()
                    .OfType<Sandbox.ModAPI.IMyShipConnector>()
                    .FirstOrDefault(c => c.EntityId == _activeNativeFlight.TargetConnectorId);

                if (myConn == null || targetConn == null)
                {
                    _activeNativeFlight = null;
                    StopNativeAi(grid);
                    return;
                }

                if (myConn.Status == MyShipConnectorStatus.Connected)
                {
                    string dockLabel = _activeNativeFlight.Label;
                    _activeNativeFlight = null;
                    StopNativeAi(grid);
                    OnNativeFlightCompleted(grid, $"Acoplamiento completado con '{dockLabel}'.");
                    return;
                }

                if (myConn.Status == MyShipConnectorStatus.Connectable)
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

                if ((DateTime.UtcNow - _activeNativeFlight.StartedUtc).TotalSeconds > 45.0)
                {
                    string dockLabel = _activeNativeFlight.Label;
                    _activeNativeFlight = null;
                    StopNativeAi(grid);
                    AbortChainWithExplanation($"Acoplamiento con '{dockLabel}'", "Tiempo de espera agotado durante la alineación final.");
                    return;
                }

                Vector3D destFwd = targetConn.WorldMatrix.Forward;
                Vector3D wantConnFwd = -destFwd;
                Vector3D curConnFwd = myConn.WorldMatrix.Forward;
                Vector3D planetUp = hasGrav ? (-(Vector3D)grav / gravMag) : ctrl.WorldMatrix.Up;

                Vector3D rotError = Vector3D.Dot(curConnFwd, wantConnFwd) < -0.80
                    ? (Math.Abs(Vector3D.Dot(wantConnFwd, planetUp)) >= 0.7 ? ctrl.WorldMatrix.Right : planetUp)
                    : Vector3D.Cross(curConnFwd, wantConnFwd);

                if (hasGrav && Math.Abs(Vector3D.Dot(wantConnFwd, planetUp)) < 0.7)
                    rotError += Vector3D.Cross(ctrl.WorldMatrix.Up, planetUp) * 1.5;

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

                Vector3D myFace = GetConnectorTipPosition(myConn);
                Vector3D destFace = GetConnectorTipPosition(targetConn) - (planetUp * 1.0);

                Vector3D fromDestFace = myFace - destFace;
                double axialDist = Vector3D.Dot(fromDestFace, destFwd);
                Vector3D lateralVec = fromDestFace - (destFwd * axialDist);
                double lateralErr = lateralVec.Length();

                if (_activeNativeFlight.ServoStage == 0 && rotErrMag < 0.04 && angVel.Length() < 0.05)
                {
                    _activeNativeFlight.ServoStage = 1;
                    _activeNativeFlight.IntegralVelError = Vector3D.Zero;
                }
                else if (_activeNativeFlight.ServoStage == 1 && lateralErr < 0.09 && Math.Abs(axialDist - 3.5) < 0.15)
                {
                    _activeNativeFlight.ServoStage = 2;
                }
                else if (_activeNativeFlight.ServoStage == 2 && lateralErr > 0.35)
                {
                    _activeNativeFlight.ServoStage = 1;
                }

                if (_activeNativeFlight.ServoStage == 0)
                {
                    ReleaseManualFlightOverrides(blocks, true);
                    // Reaplicar solo giroscopios mientras espera el giro
                    foreach (var g in blocks.OfType<Sandbox.ModAPI.IMyGyro>().Where(g => g.IsWorking))
                    {
                        g.GyroOverride = true;
                        g.Pitch = (float)MathHelper.Clamp(Vector3D.Dot(targetRot, g.WorldMatrix.Left),    -1.2, 1.2);
                        g.Yaw   = (float)MathHelper.Clamp(Vector3D.Dot(targetRot, g.WorldMatrix.Down),    -1.2, 1.2);
                        g.Roll  = (float)MathHelper.Clamp(Vector3D.Dot(targetRot, g.WorldMatrix.Forward), -1.2, 1.2);
                    }
                    return;
                }

                Vector3D goalPos = (_activeNativeFlight.ServoStage == 1)
                    ? destFace + (destFwd * 3.5)
                    : destFace;

                Vector3D toGoal = goalPos - myFace;
                double distToGoal = toGoal.Length();
                double maxSpd = (_activeNativeFlight.ServoStage == 1) ? 2.0 : 1.0;
                Vector3D desiredVel = distToGoal > 0.01
                    ? (toGoal / distToGoal) * MathHelper.Clamp(distToGoal * 0.9, 0.25, maxSpd)
                    : Vector3D.Zero;

                if (DateTime.UtcNow.Millisecond < 20)
                {
                    double vertErr = Vector3D.Dot(myFace - destFace, planetUp);
                    Dbg($"[Servo60Hz] Stage={_activeNativeFlight.ServoStage} axial={axialDist:0.00}m lat={lateralErr:0.00}m vertErr={vertErr:0.00}m");
                }
                ApplyServoThrust60Hz(grid, ctrl, blocks, desiredVel, grav, ref _activeNativeFlight.IntegralVelError);
                return;
            }

            // --- E. POSICIONAMIENTO ESTACIONARIO DE SOLDADURA / MOLIENDA (WORK_HOVER) ---
            if (mode == "WORK_HOVER")
            {
                ApplyHorizonLeveling60Hz(grid, ctrl, blocks, grav);
                Vector3D toWork = _activeNativeFlight.FinalTargetPos - ctrl.GetPosition();
                double dWork = toWork.Length();
                Vector3D desiredVel = dWork > 0.15
                    ? (toWork / dWork) * MathHelper.Clamp(dWork * 0.8, 0.3, 4.0)
                    : Vector3D.Zero;

                ApplyServoThrust60Hz(grid, ctrl, blocks, desiredVel, grav, ref _activeNativeFlight.IntegralVelError);

                // Encender o apagar soldadores / amoladoras directamente según distancia real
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

            // --- F. MONITOR DE MACRO-NAVEGACIÓN (NAVIGATE) ---
            if ((DateTime.UtcNow - _activeNativeFlight.StartedUtc).TotalSeconds < 1.2)
                return;

            var ai = new NativeAiCluster(blocks);
            if (ai.Flight == null || ai.Recorder == null)
            {
                _activeNativeFlight = null;
                return;
            }

            var shipPosNow = grid.WorldMatrix.Translation;
            double minClearance = 999.0;
            var planetNow = MyGamePruningStructure.GetClosestPlanet(shipPosNow);
            if (planetNow != null)
            {
                var surfPt = planetNow.GetClosestSurfacePointGlobal(ref shipPosNow);
                minClearance = Math.Min(minClearance, Vector3D.Distance(shipPosNow, surfPt));
            }

            var sphere = new BoundingSphereD(shipPosNow, 60.0);
            var nearbyEnts = new List<VRage.Game.Entity.MyEntity>();
            MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref sphere, nearbyEnts);
            foreach (var ent in nearbyEnts)
            {
                if (!(ent is MyCubeGrid otherGrid) || otherGrid == grid) continue;
                if (MyCubeGridGroups.Static?.Mechanical?.GetGroup(grid)?.Nodes.Any(n => n.NodeData == otherGrid) == true)
                    continue;
                minClearance = Math.Min(minClearance, otherGrid.PositionComp.WorldAABB.Distance(shipPosNow));
            }

            if (minClearance < 15.0)
            {
                ai.Flight.PrecisionMode = true;
                ai.Flight.SpeedLimit = (float)MathHelper.Clamp(minClearance * 0.6, 3.0, 10.0);
            }
            else if (minClearance < 50.0)
            {
                ai.Flight.SpeedLimit = (float)MathHelper.Clamp(minClearance * 0.8, 10.0, 45.0);
            }

            var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            bool isPlaying = false;
            if (ai.Recorder.Components != null)
            {
                foreach (var comp in ai.Recorder.Components)
                {
                    var cType = comp.GetType();
                    if (!cType.Name.Contains("PathRecorder")) continue;
                    var prop = cType.GetProperty("IsPlaying", flags);
                    if (prop != null && prop.PropertyType == typeof(bool))
                        isPlaying = (bool)prop.GetValue(comp);
                    break;
                }
            }

            double distToEnd = Vector3D.Distance(grid.WorldMatrix.Translation, _activeNativeFlight.FinalTargetPos);
            if (!isPlaying || distToEnd <= 45.0)
            {
                string doneLabel = _activeNativeFlight.Label;
                bool hasMoreSteps = _mission != null && _mission.PendingStepJsons.Count > 0;
                _activeNativeFlight = null;
                StopNativeAi(grid);

                // Si no hay más pasos detrás, hacer nivelado suave de 1.5s a 60Hz antes de avisar
                if (!hasMoreSteps && StartPrecisionManeuver(grid, "LEVEL", Vector3D.Zero, $"Destino '{doneLabel}' alcanzado.", out _))
                    return;

                OnNativeFlightCompleted(grid, $"Destino '{doneLabel}' alcanzado.");
            }
        }

        private static Vector3D GetConnectorTipPosition(Sandbox.ModAPI.IMyShipConnector conn)
        {
            // WorldAABB.Center da el centro geométrico real del anillo amarillo (corrigiendo pivotes descentrados)
            var localBox = conn.PositionComp.LocalAABB;
            double halfLength = (localBox.Max.Z - localBox.Min.Z) * 0.5;
            return conn.PositionComp.WorldAABB.Center + (conn.WorldMatrix.Forward * halfLength);

        }

        private static object CreateAutopilotWaypointInstance(Type wpType, Vector3D pos, string name, MyWaypointInfo wpInfo)
        {
            var cWp = wpType.GetConstructor(new[] { typeof(MyWaypointInfo) });
            if (cWp != null) return cWp.Invoke(new object[] { wpInfo });

            var cVecStr = wpType.GetConstructor(new[] { typeof(Vector3D), typeof(string) });
            if (cVecStr != null) return cVecStr.Invoke(new object[] { pos, name });

            var cMatStr = wpType.GetConstructor(new[] { typeof(MatrixD), typeof(string) });
            if (cMatStr != null) return cMatStr.Invoke(new object[] { MatrixD.CreateTranslation(pos), name });

            var cVec = wpType.GetConstructor(new[] { typeof(Vector3D) });
            if (cVec != null) return cVec.Invoke(new object[] { pos });

            var cEmpty = wpType.GetConstructor(Type.EmptyTypes);
            if (cEmpty != null)
            {
                var inst = cEmpty.Invoke(null);
                wpType.GetProperty("Coords")?.SetValue(inst, pos);
                wpType.GetProperty("Name")?.SetValue(inst, name);
                wpType.GetProperty("Matrix")?.SetValue(inst, MatrixD.CreateTranslation(pos));
                return inst;
            }
            return null;
        }

        private bool SetNativeAiEscortMode(MyCubeGrid grid, float speedLimit, float followDistance, out string error)
        {
            error = "";
            if (grid == null) { error = "Grilla no válida"; return false; }

            var blocks = GetConstructBlocks(grid).ToList();
            var ai = new NativeAiCluster(blocks);
            if (ai.Flight == null || ai.Basic == null)
            {
                error = "Se requieren los bloques 'AI Flight (Move)' y 'AI Basic (Task)' operativos para escoltar";
                return false;
            }

            _activeNativeFlight = null;
            ReleaseManualFlightOverrides(blocks, true);
            ConfigureAiClusterExclusivity(blocks, AiRoleMode.Escort);

            ai.Flight.Enabled = true;
            ai.Flight.SpeedLimit = MathHelper.Clamp(speedLimit, 5f, 100f);
            ai.Flight.CollisionAvoidance = true;
            ai.Flight.PrecisionMode = false;
            ai.Flight.AlignToPGravity = true;

            ai.Basic.Enabled = true;
            if (ai.Basic.GetProperty("SelectedMission") != null)
                ai.Basic.SetValue<long>("SelectedMission", 0);
            if (ai.Basic.GetProperty("FollowDistance") != null)
                ai.Basic.SetValueFloat("FollowDistance", MathHelper.Clamp(followDistance, 10f, 500f));

            if (ai.Flight.GetProperty("ActivateBehavior") != null)
                ai.Flight.SetValueBool("ActivateBehavior", true);
            if (ai.Basic.GetProperty("ActivateBehavior") != null)
                ai.Basic.SetValueBool("ActivateBehavior", true);

            return true;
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
