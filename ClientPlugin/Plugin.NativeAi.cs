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
            public int DockRerouteCount = 0;
            public bool AllowEscapeBypass = false;
            public DateTime LastEscapeBypassUtc;
            public readonly HashSet<long> TriedDockConnectorIds = new HashSet<long>();
            public List<Vector3D> SafeBreadcrumbs = new();
            public DateTime LastOrbitTelUtc;
            public DateTime LastLidarLogUtc;
            public DateTime LastJumpTryUtc;
            public bool JumpRequested;
            public DateTime LastWatchdogHbUtc;
        }

        private readonly System.Collections.Concurrent.ConcurrentDictionary<long, ActiveNativeFlight> _activeFlights = new();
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

        private static void SendWatchdogHeartbeat(List<MyCubeBlock> blocks, string arg)
        {
            if (blocks == null) return;
            foreach (var pb in blocks.OfType<Sandbox.ModAPI.Ingame.IMyProgrammableBlock>())
            {
                if (pb == null || !pb.IsFunctional) continue;
                string name = pb.CustomName ?? "";
                if (name.IndexOf("[AI_CTRL]", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    pb.TryRun(arg);
                    break;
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
            {
                t.ThrustOverride = 0f;
                t.ThrustOverridePercentage = 0f;
            }
            if (enableDampeners)
            {
                foreach (var c in blocks.OfType<Sandbox.ModAPI.IMyShipController>().Where(c => c.IsFunctional))
                    c.DampenersOverride = true;
            }
            SendWatchdogHeartbeat(blocks, "HB_OFF");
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

        private static bool IsParkTagged(Sandbox.ModAPI.Ingame.IMyTerminalBlock block)
        {
            if (block == null) return false;
            string name = block.CustomName ?? "";
            string data = block.CustomData ?? "";
            return name.IndexOf("[AI_PARK]", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   data.IndexOf("[AI_PARK]", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void PrepareShipForFlight(List<MyCubeBlock> blocks)
        {
            var gears = blocks.OfType<SpaceEngineers.Game.ModAPI.Ingame.IMyLandingGear>().ToList();
            var conns = blocks.OfType<Sandbox.ModAPI.IMyShipConnector>().ToList();
            bool hasAnyParkTag = gears.Any(IsParkTagged) || conns.Any(IsParkTagged);

            foreach (var gear in gears)
            {
                if (hasAnyParkTag && !IsParkTagged(gear)) continue;
                if (gear.AutoLock) gear.AutoLock = false;
                if (gear.IsLocked) gear.Unlock();
            }
            foreach (var conn in conns)
            {
                if (hasAnyParkTag && !IsParkTagged(conn)) continue;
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

            // Si el destino está fuera del planeta (sin gravedad natural):
            // 1) despegue vertical limpio sobre la base, 2) salida radial fuera de la atmósfera,
            // 3) si la línea directa cruza el planeta, rodearlo por órbita antes de ir al destino.
            var endGrav = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(endPos);
            if (endGrav.LengthSquared() < 0.01)
            {
                Vector3D orbStartRadial = Vector3D.Normalize(startPos - planetCenter);
                double orbStartR = Vector3D.Distance(planetCenter, startPos);
                double orbitR = Math.Max(planet.MaximumRadius + 5000.0, orbStartR + 5000.0);

                // Despegue vertical corto para librar edificios/terreno antes de acelerar
                double climbClear = Math.Max(150.0, Math.Min(clearanceMeters, 400.0));
                Vector3D skyProbe = planetCenter + orbStartRadial * skyRadius;
                double localSurfR = Vector3D.Distance(planetCenter, planet.GetClosestSurfacePointGlobal(ref skyProbe));
                double orbTakeoffR = Math.Max(orbStartR + climbClear, localSurfR + 150.0);
                route.Add(new MyWaypointInfo("Takeoff", planetCenter + orbStartRadial * orbTakeoffR));

                Vector3D orbitExit = planetCenter + orbStartRadial * orbitR;
                route.Add(new MyWaypointInfo("OrbitExit", orbitExit));

                // Comprobar si el segmento orbitExit -> endPos cruza el planeta
                Vector3D seg = endPos - orbitExit;
                double segLenSq = seg.LengthSquared();
                if (segLenSq > 1.0)
                {
                    double tClosest = MathHelper.Clamp(Vector3D.Dot(planetCenter - orbitExit, seg) / segLenSq, 0.0, 1.0);
                    Vector3D closestPt = orbitExit + seg * tClosest;
                    double minSafeR = planet.MaximumRadius + 2000.0;
                    if (Vector3D.Distance(planetCenter, closestPt) < minSafeR)
                    {
                        Vector3D endRadial = Vector3D.Normalize(endPos - planetCenter);
                        double arcDot = MathHelper.Clamp(Vector3D.Dot(orbStartRadial, endRadial), -1.0, 1.0);
                        double totalAngle = Math.Acos(arcDot);
                        Vector3D rotAxis = Vector3D.Cross(orbStartRadial, endRadial);
                        if (rotAxis.LengthSquared() < 1e-6)
                        {
                            rotAxis = Vector3D.Cross(orbStartRadial, Math.Abs(orbStartRadial.Y) < 0.9 ? Vector3D.Up : Vector3D.Right);
                        }
                        rotAxis = Vector3D.Normalize(rotAxis);
                        // <= 10 grados por segmento para que la cuerda nunca baje hacia el terreno
                        int arcSteps = Math.Max(3, (int)Math.Ceiling(totalAngle / (Math.PI / 18.0)));
                        for (int k = 1; k < arcSteps; k++)
                        {
                            double theta = totalAngle * ((double)k / arcSteps);
                            QuaternionD q = QuaternionD.CreateFromAxisAngle(rotAxis, theta);
                            Vector3D arcDir = Vector3D.Normalize(Vector3D.Transform(orbStartRadial, q));
                            route.Add(new MyWaypointInfo($"OrbitArc_{k}", planetCenter + arcDir * orbitR));
                        }
                    }
                }
                route.Add(new MyWaypointInfo(finalLabel, endPos));
                return route;
            }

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

            // Despegue vertical previo por encima del pico más alto del primer tramo (evita precipicios al acelerar a 100 m/s)
            double tkStartR = Vector3D.Distance(planetCenter, startPos);
            Vector3D tkStartRadial = Vector3D.Normalize(startPos - planetCenter);
            int firstSegEnd = Math.Min(samples, Math.Max(lookRadius * 2, samples / wpCount + 2));
            double firstPeakR = tkStartR;
            for (int j = 0; j <= firstSegEnd; j++)
                if (radii[j] > firstPeakR) firstPeakR = radii[j];
            double tkTakeoffR = Math.Max(tkStartR + 120.0, Math.Max(firstPeakR + 100.0, firstPeakR + clearanceMeters));
            route.Add(new MyWaypointInfo("Takeoff", planetCenter + tkStartRadial * tkTakeoffR));

            for (int s = 1; s < wpCount; s++)
            {
                double t = (double)s / wpCount;
                int idx = (int)(t * samples);
                double maxR = 0;
                for (int j = Math.Max(0, idx - lookRadius); j <= Math.Min(samples, idx + lookRadius); j++)
                    if (radii[j] > maxR) maxR = radii[j];

                double chordR = Vector3D.Distance(planetCenter, Vector3D.Lerp(startPos, endPos, t));
                double safeR = Math.Max(chordR, Math.Max(maxR + 80.0, maxR + clearanceMeters));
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

            bool jumpRequestedOnStart = false;
            if (!loopPatrol && flightModeTag == "NAVIGATE")
                jumpRequestedOnStart = TryAutoJumpToTarget(grid, blocks, worldTarget, label);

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
                AllowCollision = !collisionAvoidance,
                JumpRequested = jumpRequestedOnStart,
                LastJumpTryUtc = jumpRequestedOnStart ? DateTime.UtcNow : DateTime.MinValue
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

        private static bool _jumpApiLogged;

        private static bool ResolveJumpDestination(Vector3D startPos, Vector3D worldTarget, out Vector3D jumpDest, out bool isOrbitalApproach)
        {
            jumpDest = worldTarget;
            isOrbitalApproach = false;

            var gravEnd = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(worldTarget);
            if (gravEnd.Length() > 0.45f)
            {
                var planet = MyGamePruningStructure.GetClosestPlanet(worldTarget);
                if (planet == null)
                    return false;

                Vector3D planetCenter = planet.PositionComp.GetPosition();
                Vector3D radial = worldTarget - planetCenter;
                if (radial.LengthSquared() < 1.0)
                    return false;
                radial.Normalize();

                double startRadius = Math.Max(Vector3D.Distance(planetCenter, worldTarget), planet.MaximumRadius) + 2000.0;
                double maxRadius = planet.MaximumRadius + 60000.0;
                bool found = false;
                for (double r = startRadius; r <= maxRadius; r += 2000.0)
                {
                    Vector3D candidate = planetCenter + radial * r;
                    var g = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(candidate);
                    if (g.Length() <= 0.35f)
                    {
                        jumpDest = candidate;
                        found = true;
                        break;
                    }
                }
                if (!found)
                    jumpDest = planetCenter + radial * maxRadius;

                // Si la línea directa startPos -> jumpDest cruza el planeta, desplazamos el punto hacia el lado de llegada
                Vector3D seg = jumpDest - startPos;
                double segLenSq = seg.LengthSquared();
                if (segLenSq > 1.0)
                {
                    double tClosest = MathHelper.Clamp(Vector3D.Dot(planetCenter - startPos, seg) / segLenSq, 0.0, 1.0);
                    Vector3D closestPt = startPos + seg * tClosest;
                    double minSafeR = planet.MaximumRadius + 2000.0;
                    if (Vector3D.Distance(planetCenter, closestPt) < minSafeR)
                    {
                        double orbR = Vector3D.Distance(planetCenter, jumpDest);
                        Vector3D approachDir = Vector3D.Normalize(startPos - planetCenter);
                        Vector3D blended = Vector3D.Normalize(radial * 0.65 + approachDir * 0.35);
                        jumpDest = planetCenter + blended * orbR;
                    }
                }

                isOrbitalApproach = true;
            }

            return Vector3D.Distance(startPos, jumpDest) >= 5000.0;
        }

        private bool TryAutoJumpToTarget(MyCubeGrid grid, List<MyCubeBlock> blocks, Vector3D worldTarget, string label)
        {
            try
            {
                Vector3D startPos = grid.WorldMatrix.Translation;
                var gravStart = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(startPos);
                if (gravStart.Length() > 0.45f)
                    return false;

                if (!ResolveJumpDestination(startPos, worldTarget, out Vector3D jumpDest, out bool isOrbitalApproach))
                    return false;

                double jumpDist = Vector3D.Distance(startPos, jumpDest);

                var allDrives = blocks.OfType<Sandbox.ModAPI.IMyJumpDrive>().Where(jd => jd.IsFunctional).ToList();
                foreach (var jd in allDrives)
                {
                    if (!jd.Enabled) jd.Enabled = true;
                }
                if (allDrives.Count == 0)
                    return false;

                if (allDrives.Any(jd => jd.Status == Sandbox.ModAPI.Ingame.MyJumpDriveStatus.Jumping))
                    return false;

                var jumpDrive = allDrives.FirstOrDefault(jd => jd.Status == Sandbox.ModAPI.Ingame.MyJumpDriveStatus.Ready);
                if (jumpDrive == null)
                {
                    var sample = allDrives[0];
                    float pct = (sample.CurrentStoredPower / Math.Max(0.01f, sample.MaxStoredPower)) * 100f;
                    Dbg($"[JumpDrive] No listo en '{grid.DisplayName}': estado={sample.Status}, carga={pct:0}%");
                    return false;
                }

                string destTag = isOrbitalApproach ? $"{label} (órbita)" : label;
                long ownerId = 0L;
                var ctrl = blocks.OfType<Sandbox.ModAPI.IMyShipController>().FirstOrDefault(c => c.IsFunctional);
                if (ctrl != null && ctrl.OwnerId != 0L)
                    ownerId = ctrl.OwnerId;
                else if (Sandbox.ModAPI.MyAPIGateway.Session?.Player != null)
                    ownerId = Sandbox.ModAPI.MyAPIGateway.Session.Player.IdentityId;

                var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

                // 1) Ruta preferida: grid.GridSystems.JumpSystem.RequestJump(...) vía reflexión sobre sobrecargas reales
                try
                {
                    var gsProp = grid.GetType().GetProperty("GridSystems", flags);
                    var gs = gsProp?.GetValue(grid);
                    var jsProp = gs?.GetType().GetProperty("JumpSystem", flags);
                    var jumpSystem = jsProp?.GetValue(gs);
                    if (jumpSystem != null)
                    {
                        var jsMethodsAll = jumpSystem.GetType().GetMethods(flags);
                        if (!_jumpApiLogged)
                        {
                            _jumpApiLogged = true;
                            foreach (var jm in jsMethodsAll.Where(m => m.Name.IndexOf("Jump", StringComparison.OrdinalIgnoreCase) >= 0))
                            {
                                string sig = string.Join(", ", jm.GetParameters().Select(p => $"{p.ParameterType.Name} {p.Name}"));
                                Dbg($"[JumpDrive-API] {jm.ReturnType.Name} {jm.Name}({sig})");
                            }
                        }

                        // Intentar salto directo sin cartel solo si la nave va sin el jugador a bordo y somos host/local
                        var localEnt = Sandbox.ModAPI.MyAPIGateway.Session?.Player?.Controller?.ControlledEntity?.Entity;
                        bool playerOnThisShip = localEnt != null && (localEnt.EntityId == grid.EntityId || localEnt.GetTopMostParent()?.EntityId == grid.EntityId);
                        var mp = Sandbox.ModAPI.MyAPIGateway.Multiplayer;
                        bool isLocalServer = mp == null || !mp.MultiplayerActive || mp.IsServer;
                        if (!playerOnThisShip && isLocalServer)
                        {
                            var directCandidates = jsMethodsAll
                                .Where(m => m.Name == "PerformJump" || m.Name == "Jump")
                                .OrderBy(m => m.Name == "PerformJump" ? 0 : 1)
                                .ThenByDescending(m => m.GetParameters().Length)
                                .ToList();
                            foreach (var dm in directCandidates)
                            {
                                var dps = dm.GetParameters();
                                if (dps.Length < 1) continue;
                                bool hasVec0 = dps[0].ParameterType == typeof(Vector3D);
                                bool hasStrVec = dps.Length >= 2 && dps[0].ParameterType == typeof(string) && dps[1].ParameterType == typeof(Vector3D);
                                if (!hasVec0 && !hasStrVec) continue;
                                try
                                {
                                    var dArgs = new object[dps.Length];
                                    int startIdx = hasStrVec ? 2 : 1;
                                    if (hasStrVec) { dArgs[0] = destTag; dArgs[1] = jumpDest; }
                                    else { dArgs[0] = jumpDest; }
                                    for (int pi = startIdx; pi < dps.Length; pi++)
                                    {
                                        var pt = dps[pi].ParameterType;
                                        if (dps[pi].HasDefaultValue) dArgs[pi] = dps[pi].DefaultValue;
                                        else if (pt == typeof(long)) dArgs[pi] = ownerId;
                                        else if (pt == typeof(long?)) dArgs[pi] = (long?)jumpDrive.EntityId;
                                        else if (pt == typeof(float)) dArgs[pi] = 0f;
                                        else if (pt == typeof(bool)) dArgs[pi] = false;
                                        else if (pt == typeof(BoundingBoxD?)) dArgs[pi] = (BoundingBoxD?)grid.PositionComp.WorldAABB;
                                        else dArgs[pi] = pt.IsValueType ? Activator.CreateInstance(pt) : null;
                                    }
                                    dm.Invoke(jumpSystem, dArgs);
                                    if (allDrives.Any(jd => jd.Status == Sandbox.ModAPI.Ingame.MyJumpDriveStatus.Jumping))
                                    {
                                        Dbg($"[JumpDrive] Salto directo sin cartel ({dm.Name}/{dps.Length} args) en '{grid.DisplayName}' -> '{destTag}' ({jumpDist / 1000.0:0.0} km)");
                                        return true;
                                    }
                                    Dbg($"[JumpDrive] {dm.Name} ({dps.Length} args) invocado sin iniciar Jumping; usando fallback RequestJump.");
                                }
                                catch (Exception exDir)
                                {
                                    Dbg($"[JumpDrive] Salto directo {dm.Name} falló ({exDir.InnerException?.Message ?? exDir.Message}); usando fallback RequestJump.");
                                }
                            }
                        }

                        var methods = jsMethodsAll
                            .Where(m => m.Name == "RequestJump")
                            .OrderByDescending(m => m.GetParameters().Length)
                            .ToList();

                        foreach (var m in methods)
                        {
                            var ps = m.GetParameters();
                            if (ps.Length < 3) continue;
                            if (ps[0].ParameterType != typeof(string) ||
                                ps[1].ParameterType != typeof(Vector3D) ||
                                ps[2].ParameterType != typeof(long))
                                continue;

                            var args = new object[ps.Length];
                            args[0] = destTag;
                            args[1] = jumpDest;
                            args[2] = ownerId;
                            for (int pi = 3; pi < ps.Length; pi++)
                            {
                                var pt = ps[pi].ParameterType;
                                if (ps[pi].HasDefaultValue)
                                    args[pi] = ps[pi].DefaultValue;
                                else if (pt == typeof(BoundingBoxD?))
                                    args[pi] = (BoundingBoxD?)grid.PositionComp.WorldAABB;
                                else if (pt == typeof(float))
                                    args[pi] = 0f;
                                else if (pt == typeof(bool))
                                    args[pi] = false;
                                else if (pt == typeof(long?))
                                    args[pi] = (long?)jumpDrive.EntityId;
                                else if (pt == typeof(long))
                                    args[pi] = jumpDrive.EntityId;
                                else
                                    args[pi] = pt.IsValueType ? Activator.CreateInstance(pt) : null;
                            }

                            m.Invoke(jumpSystem, args);
                            Dbg($"[JumpDrive] RequestJump ({ps.Length} args) en '{grid.DisplayName}' -> '{destTag}' ({jumpDist / 1000.0:0.0} km)");
                            return true;
                        }
                        Dbg($"[JumpDrive] JumpSystem encontrado pero sin sobrecarga RequestJump compatible ({methods.Count} encontradas).");
                    }
                }
                catch (Exception exJs)
                {
                    Dbg("[JumpDrive] JumpSystem.RequestJump falló: " + (exJs.InnerException?.Message ?? exJs.Message));
                }

                // 2) Fallback: asignar objetivo en MyJumpDrive y llamar Jump(false)
                var jdType = jumpDrive.GetType();
                bool targetSet = false;
                var targetProp = jdType.GetProperty("JumpTarget", flags);
                if (targetProp != null && targetProp.CanWrite)
                {
                    targetProp.SetValue(jumpDrive, (Vector3D?)jumpDest);
                    targetSet = true;
                }
                else
                {
                    var storedField = jdType.GetField("m_storedJumpTarget", flags) ?? jdType.GetField("m_jumpTarget", flags);
                    if (storedField != null)
                    {
                        var val = storedField.GetValue(jumpDrive);
                        if (storedField.FieldType == typeof(Vector3D?))
                        {
                            storedField.SetValue(jumpDrive, (Vector3D?)jumpDest);
                            targetSet = true;
                        }
                        else if (val != null)
                        {
                            var syncValProp = val.GetType().GetProperty("Value", flags);
                            if (syncValProp != null && syncValProp.CanWrite)
                            {
                                syncValProp.SetValue(val, (Vector3D?)jumpDest);
                                targetSet = true;
                            }
                        }
                    }
                }

                if (!targetSet)
                {
                    Dbg($"[JumpDrive] No se pudo fijar destino en '{jdType.Name}' (sin JumpTarget ni m_storedJumpTarget compatible).");
                    return false;
                }

                jumpDrive.Jump(false);
                var statusAfter = jumpDrive.Status;
                Dbg($"[JumpDrive] Fallback Jump(false) en '{grid.DisplayName}' -> '{destTag}' ({jumpDist / 1000.0:0.0} km, status={statusAfter})");
                return statusAfter == Sandbox.ModAPI.Ingame.MyJumpDriveStatus.Jumping ||
                       statusAfter == Sandbox.ModAPI.Ingame.MyJumpDriveStatus.Ready;
            }
            catch (Exception ex)
            {
                Dbg("[JumpDrive] No se pudo activar salto automático: " + (ex.InnerException?.Message ?? ex.Message));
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
                            var hitEnt = MyEntities.GetEntityById(info.EntityId);
                            bool isSelfHit = hitEnt != null &&
                                (hitEnt.EntityId == grid.EntityId || hitEnt.GetTopMostParent()?.EntityId == grid.EntityId);
                            bool isMechSubgrid = hitEnt is MyCubeGrid otherCamGrid &&
                                MyCubeGridGroups.Static?.Mechanical?.GetGroup(grid)?.Nodes.Any(n => n.NodeData == otherCamGrid) == true;
                            bool isInsideOwnHull = DistanceFromShipHull(grid, info.HitPosition.Value) < 0.05;
                            if (!isSelfHit && !isMechSubgrid && !isInsideOwnHull)
                            {
                                hitEntityId = info.EntityId;
                                return info.HitPosition.Value;
                            }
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
                    if (h.HitEntity.GetTopMostParent()?.EntityId == grid.EntityId) continue;
                    if (h.HitEntity is MyCubeGrid otherGrid &&
                        MyCubeGridGroups.Static?.Mechanical?.GetGroup(grid)?.Nodes.Any(n => n.NodeData == otherGrid) == true)
                        continue;
                    if (DistanceFromShipHull(grid, h.Position) < 0.05) continue;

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

            double clearanceMargin = mode == "GRIND" ? 0.10 : (mode == "LAND" ? 0.15 : (isPrecision ? 0.9 : Math.Max(5.0, shipRadius * 0.35)));

            bool hasGrav = grav.LengthSquared() > 0.01;
            double gravMag = grav.Length();
            Vector3D planetUp = hasGrav ? (-Vector3D.Normalize(grav)) : ctrl.WorldMatrix.Up;

            Vector3D scanVec = curVel.LengthSquared() > 4.0 ? curVel : desiredVel;
            if (scanVec.LengthSquared() < 0.04)
                return desiredVel;

            Vector3D moveDir = Vector3D.Normalize(scanVec);
            double brakeAccel = Math.Max(0.15, GetDirectionalBrakeAccel(blocks, mass, grav, moveDir) * 0.7);
            double stopDist = (refSpeed * refSpeed) / (2.0 * brakeAccel);
            double scanRange = shipRadius + clearanceMargin + (stopDist * 1.2) + 2.0;

            Vector3D rightAxis = Vector3D.Cross(moveDir, planetUp);
            if (rightAxis.LengthSquared() < 0.01) rightAxis = ctrl.WorldMatrix.Right;
            else rightAxis.Normalize();
            Vector3D upAxis = Vector3D.Cross(rightAxis, moveDir);

            double spanUp    = Math.Max(0.8, half.Y * 0.85);
            double spanRight = Math.Max(0.8, half.X * 0.85);

            var hullWm = grid.WorldMatrix;
            double fwdHalf = Math.Abs(Vector3D.Dot(moveDir, hullWm.Right)) * half.X
                           + Math.Abs(Vector3D.Dot(moveDir, hullWm.Up)) * half.Y
                           + Math.Abs(Vector3D.Dot(moveDir, hullWm.Forward)) * half.Z;
            Vector3D frontOrigin = shipCenter + moveDir * (fwdHalf + (isPrecision ? 0.1 : 0.3));

            Vector3D[] rayOrigins =
            {
                frontOrigin + upAxis * spanUp,
                frontOrigin - upAxis * spanUp,
                frontOrigin + rightAxis * spanRight,
                frontOrigin - rightAxis * spanRight,
                frontOrigin
            };

            var cameras = blocks.OfType<Sandbox.ModAPI.IMyCameraBlock>().Where(c => c.IsWorking).ToList();
            double minHullDist = double.MaxValue;
            long minHitId = 0;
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
                    minHitId = hitId;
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
                    double vertBrake = Math.Max(0.15, GetDirectionalBrakeAccel(blocks, mass, grav, downDir) * 0.65);
                    double vertStopDist = (downSpeed * downSpeed) / (2.0 * vertBrake);

                    Vector3D groundProbe = shipCenter + downDir * Math.Max(15.0, vertStopDist + 10.0);
                    Vector3D surfPt = planet.GetClosestSurfacePointGlobal(ref groundProbe);
                    double groundDist = DistanceFromShipHull(grid, surfPt);

                    double freeVert = Math.Max(0.0, groundDist - clearanceMargin);
                    double maxDownSpd = Math.Sqrt(2.0 * vertBrake * freeVert);

                    double desiredDown = Vector3D.Dot(desiredVel, downDir);
                    if (desiredDown > maxDownSpd)
                    {
                        if ((mode == "NAVIGATE" || mode == "GRIND" || mode == "WELD") && flightState != null && (DateTime.UtcNow - flightState.LastLidarLogUtc).TotalSeconds >= 2.0)
                        {
                            flightState.LastLidarLogUtc = DateTime.UtcNow;
                            Dbg($"[lidar-brake] cause=ground groundDist={groundDist:0.0}m desiredDown={desiredDown:0.0}m/s maxDown={maxDownSpd:0.0}m/s spd={curVel.Length():0.0}m/s");
                        }
                        desiredVel -= downDir * (desiredDown - maxDownSpd);
                    }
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
                {
                    if ((mode == "NAVIGATE" || mode == "GRIND" || mode == "WELD") && flightState != null && (DateTime.UtcNow - flightState.LastLidarLogUtc).TotalSeconds >= 2.0)
                    {
                        flightState.LastLidarLogUtc = DateTime.UtcNow;
                        var hEnt = minHitId != 0 ? MyEntities.GetEntityById(minHitId) : null;
                        string hName = hEnt != null ? (hEnt.DisplayName ?? hEnt.Name ?? minHitId.ToString()) : minHitId.ToString();
                        string hType = hEnt != null ? hEnt.GetType().Name : "null";
                        Dbg($"[lidar-brake] cause=ray hit='{hName}' type={hType} hullDist={minHullDist:0.0}m scanRange={scanRange:0.0}m closing={closingDesired:0.0}m/s maxAllowed={maxAllowedSpd:0.0}m/s spd={curVel.Length():0.0}m/s");
                    }
                    safeVel -= moveDir * (closingDesired - maxAllowedSpd);
                }

                if (minHullDist < clearanceMargin)
                    safeVel -= moveDir * MathHelper.Clamp((clearanceMargin - minHullDist) * 1.5, 0.5, 10.0);

                // Sin salto ciego hacia arriba: ComputeSafeVelocity60Hz solo frena físicamente;
                // el esquive geométrico real lo hace A* 3D (TryPlanLocalPath3D / TryPlanWorkPath3D).
            }
            return safeVel;
        }

        // === CAPA BASE 3: CONTROLADOR SERVO PID DE EMPUJE (60 HZ) ===
        private void ApplyServoThrust60Hz(MyCubeGrid grid, Sandbox.ModAPI.IMyShipController ctrl, List<MyCubeBlock> blocks, Vector3D desiredVel, Vector3D grav, ref Vector3D integralErr, string orbitWpName = null, double orbitWpDist = 0.0, double orbitTargetSpd = 0.0)
        {
            Vector3D safeDesiredVel = ComputeSafeVelocity60Hz(grid, ctrl, blocks, desiredVel, grav, _activeNativeFlight);
            bool inVerifiedEscape = _activeNativeFlight != null &&
                                      _activeNativeFlight.AllowEscapeBypass &&
                                      _activeNativeFlight.RouteQueue != null &&
                                      _activeNativeFlight.RouteIndex >= 0 &&
                                      _activeNativeFlight.RouteIndex < _activeNativeFlight.RouteQueue.Count &&
                                      _activeNativeFlight.RouteQueue[_activeNativeFlight.RouteIndex].Name == "UnstuckHop";
            if (_activeNativeFlight != null && _activeNativeFlight.AllowEscapeBypass && !inVerifiedEscape)
                _activeNativeFlight.AllowEscapeBypass = false;
            if (!inVerifiedEscape)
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

            if (_activeNativeFlight != null && (DateTime.UtcNow - _activeNativeFlight.LastWatchdogHbUtc).TotalSeconds >= 0.5)
            {
                _activeNativeFlight.LastWatchdogHbUtc = DateTime.UtcNow;
                SendWatchdogHeartbeat(blocks, "HB");
            }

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

            if (orbitWpName != null && _activeNativeFlight != null && (DateTime.UtcNow - _activeNativeFlight.LastOrbitTelUtc).TotalSeconds >= 2.0)
            {
                _activeNativeFlight.LastOrbitTelUtc = DateTime.UtcNow;
                Vector3D telUp = grav.LengthSquared() > 0.01 ? -Vector3D.Normalize(grav) : ctrl.WorldMatrix.Up;
                int upAx = GetAxisIndex(telUp);
                double fUp = Math.Max(0.0, Vector3D.Dot(reqForceN, axes[upAx]));
                double elecUpPct = capElectric[upAx] > 1.0 ? MathHelper.Clamp(fUp / capElectric[upAx], 0.0, 1.0) * 100.0 : 0.0;
                double hydroUpNeed = Math.Max(0.0, fUp - capElectric[upAx]);
                double hydroUpPct = capHydro[upAx] > 1.0 ? MathHelper.Clamp(hydroUpNeed / capHydro[upAx], 0.0, 1.0) * 100.0 : 0.0;
                Dbg($"[orbit-tel] wp={orbitWpName} dist={orbitWpDist:0.0}m spd={curVel.Length():0.0}m/s targetSpd={orbitTargetSpd:0.0}m/s safeSpd={safeDesiredVel.Length():0.0}m/s safeVel=({safeDesiredVel.X:0.0},{safeDesiredVel.Y:0.0},{safeDesiredVel.Z:0.0}) elecUp={elecUpPct:0}% ({capElectric[upAx] / 1000.0:0}kN) hydroUp={hydroUpPct:0}% ({capHydro[upAx] / 1000.0:0}kN)");
            }
        }

        private static bool IsSmallConnector(Sandbox.ModAPI.IMyShipConnector c)
        {
            if (c == null || c.CubeGrid.GridSizeEnum == VRage.Game.MyCubeSize.Large) return false;
            string sub = c.BlockDefinition.SubtypeName ?? "";
            return sub.IndexOf("ConnectorSmall", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // === BUCLE PRINCIPAL UNIFICADO A 60 HZ ===
        private void ProcessNativeAiFlightMonitor()
        {
            if (_activeFlights.Count == 0) return;
            long savedFlightGridId = _currentFlightGridId;
            var ids = _activeFlights.Keys.ToList();
            for (int i = 0; i < ids.Count; i++)
            {
                long gid = ids[i];
                if (!_activeFlights.ContainsKey(gid)) continue;
                _currentFlightGridId = gid;
                ProcessSingleNativeAiFlightMonitor();
            }
            _currentFlightGridId = savedFlightGridId;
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
            if (mode == "NAVIGATE" || mode == "PATROL" || mode == "LAND" || mode == "DOCK" || mode == "WELD" || mode == "GRIND" || mode == "MINE")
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

                    bool occupiedByOther = (targetConn.Status == MyShipConnectorStatus.Connected || targetConn.Status == MyShipConnectorStatus.Connectable) &&
                        targetConn.OtherConnector != null &&
                        targetConn.OtherConnector.CubeGrid?.EntityId != grid.EntityId;
                    bool reservedByOtherFlight = _activeFlights.Values.Any(f =>
                        f.GridId != grid.EntityId && f.Mode == "DOCK" && f.TargetConnectorId == targetConn.EntityId &&
                        (f.StartedUtc < _activeNativeFlight.StartedUtc ||
                         (f.StartedUtc == _activeNativeFlight.StartedUtc && f.GridId < grid.EntityId)));
                    if (occupiedByOther || reservedByOtherFlight)
                    {
                        var shipCenterCur = grid.PositionComp.WorldAABB.Center;
                        var freeOwnConns = blocks.OfType<Sandbox.ModAPI.IMyShipConnector>()
                            .Where(c => c.IsFunctional && c.Status != MyShipConnectorStatus.Connected)
                            .ToList();
                        bool shipHasSmall = freeOwnConns.Any(IsSmallConnector);
                        bool shipHasStd = freeOwnConns.Any(c => !IsSmallConnector(c));
                        var targetMechGroup = MyCubeGridGroups.Static?.Mechanical?.GetGroup(targetGrid);
                        var targetGroupGrids = targetMechGroup != null
                            ? targetMechGroup.Nodes.Select(n => n.NodeData).Where(g => g != null && g.EntityId != grid.EntityId)
                            : new[] { targetGrid };
                        var altConn = targetGroupGrids
                            .SelectMany(g => g.GetFatBlocks<MyCubeBlock>().OfType<Sandbox.ModAPI.IMyShipConnector>())
                            .Where(c => c.IsFunctional && c.EntityId != targetConn.EntityId &&
                                        c.Status != MyShipConnectorStatus.Connected &&
                                        !(c.Status == MyShipConnectorStatus.Connectable && c.OtherConnector != null && c.OtherConnector.CubeGrid?.EntityId != grid.EntityId) &&
                                        (IsSmallConnector(c) ? shipHasSmall : shipHasStd) &&
                                        !_activeFlights.Values.Any(f => f.GridId != grid.EntityId && f.Mode == "DOCK" && f.TargetConnectorId == c.EntityId))
                            .OrderBy(c => Vector3D.DistanceSquared(c.WorldMatrix.Translation, shipCenterCur))
                            .FirstOrDefault();
                        if (altConn != null)
                        {
                            if (!altConn.Enabled) altConn.Enabled = true;
                            Vector3D altFace = GetConnectorTipPosition(altConn);
                            Vector3D altFwd = altConn.WorldMatrix.Forward;
                            double shipRad = grid.PositionComp.LocalAABB.HalfExtents.Length();
                            Vector3D altEntry = altFace + altFwd * Math.Max(shipRad + 6.0, shipRad * 1.4 + 4.0);
                            string altLabel = string.IsNullOrWhiteSpace(altConn.CustomName) ? targetGrid.DisplayName : altConn.CustomName;
                            _activeNativeFlight.TargetGridId = altConn.CubeGrid.EntityId;
                            _activeNativeFlight.TargetConnectorId = altConn.EntityId;
                            _activeNativeFlight.Label = altLabel;
                            _activeNativeFlight.AuthorizedContactPos = altFace;
                            _activeNativeFlight.FinalTargetPos = altFace;
                            route.Clear();
                            double altEntryDist = Vector3D.Distance(shipCenterCur, altEntry);
                            if (altEntryDist <= 120.0 && TryPlanLocalPath3D(grid, altEntry, "DockEntry", out var altWps, out string altReason, maxGoalRadius: 3) && altWps != null && altWps.Count > 0)
                            {
                                route.AddRange(altWps);
                                _activeNativeFlight.MaxCruiseSpeed = 3.5f;
                                Dbg($"[DOCK] Conector ocupado/reservado en '{targetGrid.DisplayName}'; redirigiendo a '{altLabel}' ({altReason}).");
                            }
                            else
                            {
                                route.Add(new MyWaypointInfo("DockEntry", altEntry));
                                _activeNativeFlight.MaxCruiseSpeed = 6f;
                                Dbg($"[DOCK] Conector ocupado/reservado en '{targetGrid.DisplayName}'; redirigiendo a '{altLabel}' (directo).");
                            }
                            route.Add(new MyWaypointInfo(altLabel, altFace));
                            _activeNativeFlight.RouteIndex = 0;
                            return;
                        }
                        string dockLbl = _activeNativeFlight.Label;
                        _activeNativeFlight = null;
                        StopNativeAi(grid);
                        _currentMissionGridId = grid.EntityId;
                        AbortChainWithExplanation($"Acoplamiento con '{dockLbl}'", $"Todos los conectores de '{targetGrid.DisplayName}' están ocupados o reservados.");
                        return;
                    }

                    Vector3D destFwd = targetConn.WorldMatrix.Forward;
                    Vector3D wantConnFwd = -destFwd;
                    Vector3D destFace = GetConnectorTipPosition(targetConn);

                    route[route.Count - 1] = new MyWaypointInfo(_activeNativeFlight.Label, destFace);
                    _activeNativeFlight.AuthorizedContactPos = destFace;

                    bool destIsSmallConn = IsSmallConnector(targetConn);
                    activeDockConn = blocks.OfType<Sandbox.ModAPI.IMyShipConnector>()
                        .Where(c => c.IsFunctional &&
                            (c.Status != MyShipConnectorStatus.Connected || c.OtherConnector?.EntityId == targetConn.EntityId))
                        .Where(c => IsSmallConnector(c) == destIsSmallConn)
                        .OrderByDescending(c => c.Status == MyShipConnectorStatus.Connectable ? 2 : 0)
                        .ThenByDescending(c => IsParkTagged(c) ? 1 : 0)
                        .ThenByDescending(c => Vector3D.Dot(c.WorldMatrix.Forward, wantConnFwd))
                        .FirstOrDefault();

                    if (activeDockConn == null)
                    {
                        string dockLabel = _activeNativeFlight.Label;
                        _activeNativeFlight = null;
                        StopNativeAi(grid);
                        _currentMissionGridId = grid.EntityId;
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

                    if (activeDockConn.Status == MyShipConnectorStatus.Connectable &&
                        activeDockConn.OtherConnector?.EntityId == targetConn.EntityId)
                    {
                        activeDockConn.Connect();
                        if (activeDockConn.Status == MyShipConnectorStatus.Connected &&
                            activeDockConn.OtherConnector?.EntityId == targetConn.EntityId)
                        {
                            string lbl = _activeNativeFlight.Label;
                            _activeNativeFlight = null;
                            StopNativeAi(grid);
                            OnNativeFlightCompleted(grid, $"Acoplamiento completado con '{lbl}'.");
                            return;
                        }
                    }
                }

                // --- Lógica específica de MINE ---
                if (mode == "MINE")
                {
                    var drillProf = ComputeDrillProfile(grid);
                    if (drillProf.HasDrills)
                    {
                        customCurrentFwd = drillProf.DrillForwardWorld;
                        if (_mission != null && _mission.MineNormal.LengthSquared() > 0.1)
                            customWantFwd = _mission.MineNormal;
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
                    Vector3D toolOrigin = shipPos;
                    if (mode == "WELD")
                    {
                        var bestWelder = blocks.OfType<Sandbox.ModAPI.IMyShipWelder>()
                            .Where(w => w.IsFunctional)
                            .OrderBy(w => Vector3D.DistanceSquared(w.WorldMatrix.Translation, aimTarget))
                            .FirstOrDefault();
                        shipPos = GetWorkShipComWorld(grid);
                        if (bestWelder != null)
                        {
                            toolFwd = bestWelder.WorldMatrix.Forward;
                            toolOrigin = bestWelder.WorldMatrix.Translation + bestWelder.WorldMatrix.Forward * bestWelder.PositionComp.LocalAABB.HalfExtents.Z;
                        }
                        var weldTgtGrid = MyEntities.GetEntityById(_activeNativeFlight.WorkTargetGridId) as MyCubeGrid;
                        bool isSmallWeldTarget = weldTgtGrid != null && weldTgtGrid.GridSizeEnum == VRage.Game.MyCubeSize.Small;
                        double maxWeldOnDist = isSmallWeldTarget ? 5.0 : 6.5;
                        double weldCloseOnDist = isSmallWeldTarget ? 1.6 : 2.6;
                        double minWeldOnDot = isSmallWeldTarget ? 0.50 : 0.40;
                        foreach (var w in blocks.OfType<Sandbox.ModAPI.IMyShipWelder>().Where(w => w.IsFunctional))
                        {
                            Vector3D wHead = w.WorldMatrix.Translation + w.WorldMatrix.Forward * w.PositionComp.LocalAABB.HalfExtents.Z;
                            Vector3D toWeldAim = aimTarget - wHead;
                            double weldAimDist = toWeldAim.Length();
                            double weldAimDot = weldAimDist > 0.05 ? Vector3D.Dot(w.WorldMatrix.Forward, toWeldAim / weldAimDist) : 1.0;
                            w.Enabled = weldAimDist <= weldCloseOnDist || (weldAimDist <= maxWeldOnDist && weldAimDot >= minWeldOnDot);
                        }
                    }
                    else
                    {
                        var bestGrinder = blocks.OfType<Sandbox.ModAPI.IMyShipGrinder>()
                            .Where(g => g.IsFunctional)
                            .OrderBy(g => Vector3D.DistanceSquared(g.WorldMatrix.Translation, aimTarget))
                            .FirstOrDefault();
                        shipPos = GetWorkShipComWorld(grid);
                        if (bestGrinder != null)
                        {
                            toolFwd = bestGrinder.WorldMatrix.Forward;
                            toolOrigin = bestGrinder.WorldMatrix.Translation + bestGrinder.WorldMatrix.Forward * bestGrinder.PositionComp.LocalAABB.HalfExtents.Z;
                        }
                        var grindTgtGrid = MyEntities.GetEntityById(_activeNativeFlight.WorkTargetGridId) as MyCubeGrid;
                        bool isSmallGrindTarget = grindTgtGrid != null && grindTgtGrid.GridSizeEnum == VRage.Game.MyCubeSize.Small;
                        double maxGrindOnDist = isSmallGrindTarget ? 5.0 : 6.0;
                        double grindCloseOnDist = isSmallGrindTarget ? 1.6 : 2.6;
                        double minGrindOnDot = isSmallGrindTarget ? 0.50 : 0.40;
                        foreach (var g in blocks.OfType<Sandbox.ModAPI.IMyShipGrinder>().Where(g => g.IsFunctional))
                        {
                            Vector3D gHead = g.WorldMatrix.Translation + g.WorldMatrix.Forward * g.PositionComp.LocalAABB.HalfExtents.Z;
                            Vector3D toGrindAim = aimTarget - gHead;
                            double grindAimDist = toGrindAim.Length();
                            double grindAimDot = grindAimDist > 0.05 ? Vector3D.Dot(g.WorldMatrix.Forward, toGrindAim / grindAimDist) : 1.0;
                            g.Enabled = grindAimDist <= grindCloseOnDist || (grindAimDist <= maxGrindOnDist && grindAimDot >= minGrindOnDot);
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
                            // Reserva >= 15% de sustentación vertical y tope de inclinación de trabajo hasta ±22° (cos 22° = 0.927)
                            double minCos = MathHelper.Clamp((weightN * 1.15) / Math.Max(1.0, maxUpThrust), 0.927, 1.0);
                            double maxSinTilt = Math.Sqrt(Math.Max(0.0, 1.0 - minCos * minCos));
                            if (toAim.LengthSquared() < 2.25) maxSinTilt = 0.0;
                            double safeTilt30 = Math.Min(0.375, maxSinTilt);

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
                    bool isWorkMode = mode == "WELD" || mode == "GRIND";
                    Vector3D rotError;
                    if (isWorkMode)
                    {
                        rotError = ComputeDecoupledWorkRotError(curFwd, wantFwd, ctrl.WorldMatrix.Up, planetUp, hasGrav);
                    }
                    else
                    {
                        rotError = Vector3D.Dot(curFwd, wantFwd) < -0.80
                            ? (Math.Abs(Vector3D.Dot(wantFwd, planetUp)) >= 0.7 ? ctrl.WorldMatrix.Right : planetUp)
                            : Vector3D.Cross(curFwd, wantFwd);
                        if (hasGrav && Math.Abs(Vector3D.Dot(wantFwd, planetUp)) < 0.95)
                        {
                            Vector3D wantRight = Vector3D.Cross(wantFwd, planetUp);
                            if (wantRight.LengthSquared() > 0.001)
                            {
                                wantRight.Normalize();
                                Vector3D wantUp = Vector3D.Cross(wantRight, wantFwd);
                                rotError += Vector3D.Cross(ctrl.WorldMatrix.Up, wantUp) * 1.2;
                            }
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
                double finalReach = mode == "DOCK" ? 0.08 : (mode == "GRIND" ? 0.75 : (mode == "WELD" ? 0.15 : (isLocalAstarNav ? 3.5 : Math.Max(5.0, shipHalfExtent * 0.5))));
                string curWpName = route[_activeNativeFlight.RouteIndex].Name ?? "";
                bool isNavPathWp = !isFinalWp && curWpName == "NavPath";
                bool isVerticalOrOrbitalWp = curWpName == "Takeoff" || curWpName == "OrbitExit" || curWpName.StartsWith("OrbitArc_");
                double passReach  = (isLocalAstarNav || isNavPathWp) ? 3.5 : ((mode == "WELD" || mode == "GRIND") ? 2.0 : (isWorkOrDock ? 1.2 : Math.Max(35.0, shipHalfExtent * 2.5)));
                bool reachedWp = isFinalWp
                    ? (distToWp <= finalReach)
                    : ((isTightPath || isVerticalOrOrbitalWp) ? distToWp <= passReach : horizDist <= passReach);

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
                            var alignTgtGrid = MyEntities.GetEntityById(_activeNativeFlight.WorkTargetGridId) as MyCubeGrid;
                            bool isSmallAlign = mode == "WELD" && alignTgtGrid != null && alignTgtGrid.GridSizeEnum == VRage.Game.MyCubeSize.Small;
                            var prevFsm = GetWorkFsmState(grid.EntityId);
                            double enterAlignDot = isSmallAlign ? 0.90 : (mode == "GRIND" ? 0.78 : 0.90);
                            double minAlignDot = (prevFsm == WorkFsmState.Insert || prevFsm == WorkFsmState.Work)
                                ? (isSmallAlign ? 0.80 : (mode == "GRIND" ? 0.65 : 0.78))
                                : enterAlignDot;
                            double alignDot = Vector3D.Dot(customCurrentFwd.Value, customWantFwd.Value);
                            double shipAngSpdAlign = grid.Physics != null ? grid.Physics.AngularVelocity.Length() : 0.0;
                            bool weldAngSettleHold = mode == "WELD"
                                && prevFsm != WorkFsmState.Insert
                                && prevFsm != WorkFsmState.Work
                                && shipAngSpdAlign > 0.15;
                            if (alignDot < minAlignDot || weldAngSettleHold)
                            {
                                // Terminar de alinear la proa antes de avanzar recto hacia el bloque (si está trabada rotando, retroceder)
                                SetWorkFsmState(grid.EntityId, WorkFsmState.Rotate, $"dot={alignDot:0.00}<{minAlignDot:0.00} distWp={distToWp:0.00}m");
                                if (TryEscapeIfRotationStuck(grid, ctrl, blocks, route, _activeNativeFlight, shipPos, customCurrentFwd.Value, planetUp, alignDot))
                                    return;
                                if ((mode == "GRIND" || mode == "WELD") && (DateTime.UtcNow - _activeNativeFlight.LastLidarLogUtc).TotalSeconds >= 2.0)
                                {
                                    _activeNativeFlight.LastLidarLogUtc = DateTime.UtcNow;
                                    Vector3D avDbg = grid.Physics != null ? (Vector3D)grid.Physics.AngularVelocity : VRageMath.Vector3D.Zero;
                                    string alignTag = mode == "GRIND" ? "grind-align" : "weld-align";
                                    Dbg($"[{alignTag}] hold alignDot={alignDot:0.00}<{minAlignDot:0.00} angSpd={avDbg.Length():0.00} fUp={VRageMath.Vector3D.Dot(customCurrentFwd.Value, planetUp):0.00} wUp={VRageMath.Vector3D.Dot(customWantFwd.Value, planetUp):0.00} ang=({VRageMath.Vector3D.Dot(avDbg, ctrl.WorldMatrix.Right):0.00},{VRageMath.Vector3D.Dot(avDbg, ctrl.WorldMatrix.Up):0.00},{VRageMath.Vector3D.Dot(avDbg, ctrl.WorldMatrix.Forward):0.00}) distWp={distToWp:0.00}m");
                                }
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
                            ? (grid.GridSizeEnum == VRage.Game.MyCubeSize.Large ? -0.20 : -0.35)
                            : (grid.GridSizeEnum == VRage.Game.MyCubeSize.Large ? -0.25 : -0.45);
                        double minTipDist = (workGridObj != null && workGridObj.GridSizeEnum == VRage.Game.MyCubeSize.Large) ? 0.65 : 0.15;
                        double desiredTipDist = Math.Max(minTipDist, targetBlockHalf + toolReachPad);
                        var curWorkFsm = GetWorkFsmState(grid.EntityId);
                        double insertExitMargin = curWorkFsm == WorkFsmState.Work ? 0.25 : 0.10;
                        if (tipDist > desiredTipDist + insertExitMargin)
                        {
                            Vector3D toCenter = aimPt - activeTip;
                            Vector3D insDir = ((mode == "GRIND" || mode == "WELD") && toCenter.LengthSquared() > 0.0025)
                                ? Vector3D.Normalize(toCenter)
                                : (_activeNativeFlight.WorkInsertDir.HasValue && _activeNativeFlight.WorkInsertDir.Value.LengthSquared() > 0.1
                                    ? Vector3D.Normalize(_activeNativeFlight.WorkInsertDir.Value)
                                    : (toCenter.LengthSquared() > 0.0025 ? Vector3D.Normalize(toCenter) : ctrl.WorldMatrix.Forward));
                            SetWorkFsmState(grid.EntityId, WorkFsmState.Insert, $"tipDist={tipDist:0.00}m->{desiredTipDist:0.00}m");
                            double creepSpd = MathHelper.Clamp((tipDist - desiredTipDist) * 0.6, 0.35, 0.9);
                            ApplyServoThrust60Hz(grid, ctrl, blocks, insDir * creepSpd, grav, ref _activeNativeFlight.IntegralVelError);
                            return;
                        }

                        SetWorkFsmState(grid.EntityId, WorkFsmState.Work, $"tipDist={tipDist:0.00}m");
                        // Punta a distancia de trabajo: mantener hover estacionario
                        if ((mode == "GRIND" || mode == "WELD") && (DateTime.UtcNow - _activeNativeFlight.LastLidarLogUtc).TotalSeconds >= 2.0)
                        {
                            _activeNativeFlight.LastLidarLogUtc = DateTime.UtcNow;
                            string insTag = mode == "GRIND" ? "grind-ins" : "weld-ins";
                            int tFunc = mode == "GRIND" ? blocks.OfType<Sandbox.ModAPI.IMyShipGrinder>().Count(g => g.IsFunctional) : blocks.OfType<Sandbox.ModAPI.IMyShipWelder>().Count(w => w.IsFunctional); int tOn = mode == "GRIND" ? blocks.OfType<Sandbox.ModAPI.IMyShipGrinder>().Count(g => g.IsFunctional && g.Enabled) : blocks.OfType<Sandbox.ModAPI.IMyShipWelder>().Count(w => w.IsFunctional && w.Enabled); Dbg($"[{insTag}] hover tipDist={tipDist:0.00}m desired={desiredTipDist:0.00}m distWp={distToWp:0.00}m tools={tFunc}(on={tOn}) tgt={(workGridObj?.GridSizeEnum.ToString() ?? "?")}");
                        }
                        ApplyServoThrust60Hz(grid, ctrl, blocks, Vector3D.Zero, grav, ref _activeNativeFlight.IntegralVelError);
                        return;
                    }
                    if (mode == "WELD" || mode == "GRIND")
                        Dbg($"[Pilot60Hz] Waypoint intermedio '{route[_activeNativeFlight.RouteIndex].Name}' superado (dist={distToWp:0.00}m), bajando al bloque.");
                    _activeNativeFlight.RouteIndex++;
                    return;
                }

                if (mode == "NAVIGATE" && !_activeNativeFlight.LoopRoute && !_activeNativeFlight.JumpRequested && gravMag <= 0.45 &&
                    (DateTime.UtcNow - _activeNativeFlight.LastJumpTryUtc).TotalSeconds >= 15.0 &&
                    Vector3D.Distance(shipPos, _activeNativeFlight.FinalTargetPos) >= 5000.0)
                {
                    _activeNativeFlight.LastJumpTryUtc = DateTime.UtcNow;
                    if (TryAutoJumpToTarget(grid, blocks, _activeNativeFlight.FinalTargetPos, _activeNativeFlight.Label))
                    {
                        _activeNativeFlight.JumpRequested = true;
                        if (route.Count > 1)
                            _activeNativeFlight.RouteIndex = route.Count - 1;
                    }
                }

                double maxSpd = _activeNativeFlight.MaxCruiseSpeed;
                if (mode == "DOCK" && isFinalWp) maxSpd = 1.2;
                else if (mode == "WELD" || mode == "GRIND") maxSpd = isFinalWp ? (distToWp < 6.0 ? 1.5 : 5.0) : (distToWp < 10.0 ? 4.0 : 8.5);
                else if (mode == "MINE") maxSpd = _activeNativeFlight.MaxCruiseSpeed;

                double targetSpd;
                if (isFinalWp || isTightPath)
                {
                    double mass = Math.Max(500.0, grid.Physics?.Mass ?? 1000.0);
                    Vector3D travelDir = toWp / distToWp;
                    double realBrakeAccel = Math.Max(0.15, GetDirectionalBrakeAccel(blocks, mass, grav, travelDir) * 0.45);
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
                        else if ((DateTime.UtcNow - _activeNativeFlight.StuckSinceUtc.Value).TotalSeconds >
                                 ((route[_activeNativeFlight.RouteIndex].Name == "UnstuckHop" && _activeNativeFlight.AllowEscapeBypass && (DateTime.UtcNow - _activeNativeFlight.LastEscapeBypassUtc).TotalSeconds < 3.5) ? 3.5 : 1.0))
                        {
                            _activeNativeFlight.StuckSinceUtc = null;
                            _activeNativeFlight.IntegralVelError = Vector3D.Zero;
                            _activeNativeFlight.UnstuckCount++;
                            string wpName = route[_activeNativeFlight.RouteIndex].Name;

                            if (_activeNativeFlight.UnstuckCount <= 4)
                            {
                                Vector3D fwdDir = toWp / distToWp;
                                Vector3D sideDir = Vector3D.Cross(fwdDir, planetUp);
                                if (sideDir.LengthSquared() < 0.01) sideDir = ctrl.WorldMatrix.Right;
                                else sideDir.Normalize();
                                var escCams = blocks.OfType<Sandbox.ModAPI.IMyCameraBlock>().Where(c => c.IsWorking).ToList();
                                Vector3D[] escapeDirs = _activeNativeFlight.UnstuckCount == 1
                                    ? new[] { -fwdDir, sideDir, -sideDir, planetUp, -planetUp, fwdDir }
                                    : new[] { sideDir, -sideDir, planetUp, -planetUp, -fwdDir, fwdDir };
                                Vector3D bestEscDir = -fwdDir;
                                double bestEscClear = -1.0;
                                bool escPassedGuard = false;
                                for (int ei = 0; ei < escapeDirs.Length; ei++)
                                {
                                    Vector3D eDir = escapeDirs[ei];
                                    // Validar primero con la MISMA función que frena la nave (BlockGuard)
                                    Vector3D guardedVel = ApplyBlockCollisionGuard60Hz(grid, eDir * 1.0, _activeNativeFlight);
                                    double allowedSpd = Vector3D.Dot(guardedVel, eDir);
                                    if (allowedSpd < 0.25)
                                        continue;
                                    Vector3D hitPt = CastLidarRay(grid, escCams, shipPos, eDir, 12.0, out _);
                                    double dRay = hitPt == Vector3D.Zero ? 12.0 : Vector3D.Distance(shipPos, hitPt);
                                    if (dRay > bestEscClear)
                                    {
                                        bestEscClear = dRay;
                                        bestEscDir = eDir;
                                        escPassedGuard = true;
                                    }
                                    if (dRay >= 10.0) break;
                                }
                                if (!escPassedGuard)
                                {
                                    // Fallback controlado: retroceder unos metros por el eje con más luz libre real
                                    Vector3D[] rayDirs = { -ctrl.WorldMatrix.Forward, planetUp, sideDir, -sideDir, -fwdDir };
                                    Vector3D rayBestDir = -ctrl.WorldMatrix.Forward;
                                    double rayBestClear = -1.0;
                                    for (int ri = 0; ri < rayDirs.Length; ri++)
                                    {
                                        Vector3D rd = rayDirs[ri];
                                        if (rd.LengthSquared() < 0.01) continue;
                                        rd.Normalize();
                                        Vector3D rHit = CastLidarRay(grid, escCams, shipPos, rd, 12.0, out _);
                                        double rDist = rHit == Vector3D.Zero ? 12.0 : Vector3D.Distance(shipPos, rHit);
                                        if (rDist > rayBestClear) { rayBestClear = rDist; rayBestDir = rd; }
                                        if (ri == 0 && rDist >= 4.0) break;
                                    }
                                    if (_activeNativeFlight.UnstuckCount <= 2 && rayBestClear >= 2.5)
                                    {
                                        double backDist = MathHelper.Clamp(rayBestClear * 0.5, 2.5, 4.5);
                                        Vector3D backPos = shipPos + rayBestDir * backDist;
                                        if (wpName == "UnstuckHop" && route.Count > _activeNativeFlight.RouteIndex + 1)
                                            route.RemoveAt(_activeNativeFlight.RouteIndex);
                                        _activeNativeFlight.AllowEscapeBypass = true;
                                        _activeNativeFlight.LastEscapeBypassUtc = DateTime.UtcNow;
                                        route.Insert(_activeNativeFlight.RouteIndex, new MyWaypointInfo("UnstuckHop", backPos));
                                        Dbg($"[Pilot60Hz] BlockGuard frenó los 6 ejes en '{wpName}'; retrocediendo {backDist:0.0} m (luz={rayBestClear:0.0}m) para reintentar (#{_activeNativeFlight.UnstuckCount}).");
                                        return;
                                    }
                                    string blockedLbl = _activeNativeFlight.Label;
                                    Dbg($"[Pilot60Hz] Sin dirección de escape libre de BlockGuard en '{wpName}' (dist={distToWp:0.00}m, luz={rayBestClear:0.0}m). Abortando sin re-enrutar.");
                                    _activeNativeFlight = null;
                                    StopNativeAi(grid);
                                    _currentMissionGridId = grid.EntityId;
                                    AbortChainWithExplanation($"Movimiento hacia '{blockedLbl}'", $"La nave está bloqueada en su posición actual por BlockGuard en '{wpName}' (sin escape libre).");
                                    return;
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
                                if ((mode == "WELD" || mode == "GRIND") && isFinalWp && _activeNativeFlight.UnstuckCount >= 2)
                                {
                                    bool isWeldRoce = mode == "WELD";
                                    var roceTgt = _activeNativeFlight.WorkTargetGridId != 0
                                        ? MyEntities.GetEntityById(_activeNativeFlight.WorkTargetGridId) as MyCubeGrid
                                        : null;
                                    if (roceTgt != null && _activeNativeFlight.WorkBlockPos.HasValue)
                                    {
                                        Vector3I roceCell = roceTgt.WorldToGridInteger(_activeNativeFlight.WorkBlockPos.Value);
                                        string hardKey = $"{grid.EntityId}:{roceTgt.EntityId}:{roceCell.X},{roceCell.Y},{roceCell.Z}:{(isWeldRoce ? "W" : "G")}";
                                        _hardCellRetries.TryGetValue(hardKey, out int hr);
                                        hr++;
                                        _hardCellRetries[hardKey] = hr;
                                        if (hr >= 2)
                                        {
                                            int skipSec = RegisterUnreachableSkip(roceCell, DateTime.UtcNow, isWeldRoce);
                                            _progressCell = null;
                                            _avoidFaceNormal = null;
                                            _progressRetries = 0;
                                            _hardCellRetries.Remove(hardKey);
                                            if (_mission != null)
                                            {
                                                if (isWeldRoce) _mission.WeldSingleBlockPos = null;
                                                else _mission.GrindSingleBlockPos = null;
                                            }
                                            Dbg($"[Pilot60Hz] {mode} bloqueado tras {hr} intentos por roce en cell={roceCell}. Omitiendo bloque {skipSec}s.");
                                            StopNativeAi(grid);
                                            return;
                                        }
                                    }
                                    if (_activeNativeFlight.WorkInsertDir.HasValue && _activeNativeFlight.WorkInsertDir.Value.LengthSquared() > 0.01)
                                        _avoidFaceNormal = -Vector3D.Normalize(_activeNativeFlight.WorkInsertDir.Value);
                                    Dbg($"[Pilot60Hz] {mode} bloqueado por obstáculo tras roce #{_activeNativeFlight.UnstuckCount} en '{wpName}': forzando replanificación por otra cara.");
                                    StopNativeAi(grid);
                                    return;
                                }
                                if (wpName == "UnstuckHop" && route.Count > _activeNativeFlight.RouteIndex + 1)
                                    route.RemoveAt(_activeNativeFlight.RouteIndex);
                                route.Insert(_activeNativeFlight.RouteIndex, new MyWaypointInfo("UnstuckHop", escapePos));
                                Dbg($"[Pilot60Hz] Roce detectado (#{_activeNativeFlight.UnstuckCount}, wp='{wpName}', dist={distToWp:0.00}m, vel={realSpd:0.00}m/s): escapando {escDist:0.0} m (libre={bestEscClear:0.0}m).");
                                return;
                            }

                            if (mode == "DOCK")
                            {
                                var stuckTargetGrid = MyEntities.GetEntityById(_activeNativeFlight.TargetGridId) as MyCubeGrid;
                                if (stuckTargetGrid != null)
                                {
                                    var stuckShipCenter = grid.PositionComp.WorldAABB.Center;
                                    var stuckOwnConns = blocks.OfType<Sandbox.ModAPI.IMyShipConnector>()
                                        .Where(c => c.IsFunctional && c.Status != MyShipConnectorStatus.Connected)
                                        .ToList();
                                    bool stuckHasSmall = stuckOwnConns.Any(IsSmallConnector);
                                    bool stuckHasStd = stuckOwnConns.Any(c => !IsSmallConnector(c));
                                    var stuckGroup = MyCubeGridGroups.Static?.Mechanical?.GetGroup(stuckTargetGrid);
                                    var stuckGrids = stuckGroup != null
                                        ? stuckGroup.Nodes.Select(n => n.NodeData).Where(g => g != null && g.EntityId != grid.EntityId)
                                        : new[] { stuckTargetGrid };
                                    if (_activeNativeFlight.TargetConnectorId != 0)
                                        _activeNativeFlight.TriedDockConnectorIds.Add(_activeNativeFlight.TargetConnectorId);
                                    var stuckAltConn = _activeNativeFlight.DockRerouteCount >= 3 ? null : stuckGrids
                                        .SelectMany(g => g.GetFatBlocks<MyCubeBlock>().OfType<Sandbox.ModAPI.IMyShipConnector>())
                                        .Where(c => c.IsFunctional && !_activeNativeFlight.TriedDockConnectorIds.Contains(c.EntityId) &&
                                                    c.Status != MyShipConnectorStatus.Connected &&
                                                    !(c.Status == MyShipConnectorStatus.Connectable && c.OtherConnector != null && c.OtherConnector.CubeGrid?.EntityId != grid.EntityId) &&
                                                    (IsSmallConnector(c) ? stuckHasSmall : stuckHasStd) &&
                                                    !_activeFlights.Values.Any(f => f.GridId != grid.EntityId && f.Mode == "DOCK" && f.TargetConnectorId == c.EntityId))
                                        .OrderBy(c => Vector3D.DistanceSquared(c.WorldMatrix.Translation, stuckShipCenter))
                                        .FirstOrDefault();
                                    if (stuckAltConn != null)
                                    {
                                        if (!stuckAltConn.Enabled) stuckAltConn.Enabled = true;
                                        Vector3D altFace = GetConnectorTipPosition(stuckAltConn);
                                        Vector3D altFwd = stuckAltConn.WorldMatrix.Forward;
                                        double shipRad = grid.PositionComp.LocalAABB.HalfExtents.Length();
                                        Vector3D altEntry = altFace + altFwd * Math.Max(shipRad + 6.0, shipRad * 1.4 + 4.0);
                                        string altLabel = string.IsNullOrWhiteSpace(stuckAltConn.CustomName) ? stuckAltConn.CubeGrid.DisplayName : stuckAltConn.CustomName;
                                        _activeNativeFlight.TargetGridId = stuckAltConn.CubeGrid.EntityId;
                                        _activeNativeFlight.TargetConnectorId = stuckAltConn.EntityId;
                                        _activeNativeFlight.TriedDockConnectorIds.Add(stuckAltConn.EntityId);
                                        _activeNativeFlight.DockRerouteCount++;
                                        _activeNativeFlight.Label = altLabel;
                                        _activeNativeFlight.AuthorizedContactPos = altFace;
                                        _activeNativeFlight.FinalTargetPos = altFace;
                                        _activeNativeFlight.UnstuckCount = 0;
                                        _activeNativeFlight.StuckSinceUtc = null;
                                        route.Clear();
                                        double altEntryDist = Vector3D.Distance(stuckShipCenter, altEntry);
                                        if (altEntryDist <= 120.0 && TryPlanLocalPath3D(grid, altEntry, "DockEntry", out var altWps, out string altReason, maxGoalRadius: 3) && altWps != null && altWps.Count > 0)
                                        {
                                            route.AddRange(altWps);
                                            _activeNativeFlight.MaxCruiseSpeed = 3.5f;
                                            Dbg($"[DOCK] Atascado en '{wpName}' (dist={distToWp:0.00}m); redirigiendo a '{altLabel}' ({altReason}).");
                                        }
                                        else
                                        {
                                            route.Add(new MyWaypointInfo("DockEntry", altEntry));
                                            _activeNativeFlight.MaxCruiseSpeed = 6f;
                                            Dbg($"[DOCK] Atascado en '{wpName}' (dist={distToWp:0.00}m); redirigiendo a '{altLabel}' (directo).");
                                        }
                                        route.Add(new MyWaypointInfo(altLabel, altFace));
                                        _activeNativeFlight.RouteIndex = 0;
                                        return;
                                    }
                                }
                                string stuckDockLbl = _activeNativeFlight.Label;
                                _activeNativeFlight = null;
                                StopNativeAi(grid);
                                _currentMissionGridId = grid.EntityId;
                                AbortChainWithExplanation($"Acoplamiento con '{stuckDockLbl}'", $"Atascado en '{wpName}' (dist={distToWp:0.00}m) y no hay otro conector libre compatible.");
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
                ApplyServoThrust60Hz(grid, ctrl, blocks, desiredVel, grav, ref _activeNativeFlight.IntegralVelError,
                    isVerticalOrOrbitalWp ? curWpName : null, distToWp, targetSpd);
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
                    double brakeAccel = Math.Max(0.15, GetDirectionalBrakeAccel(blocks, mass, grav, dir) * 0.65);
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
