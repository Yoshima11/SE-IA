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
            public string Mode; // "NAVIGATE", "MOVE_REL", "DOCK"
            public string Label;
            public Vector3D FinalTargetPos;
            public DateTime StartedUtc;
            public bool DockFinalPhaseEntered;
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

            ConfigureAiClusterExclusivity(blocks, loopPatrol ? AiRoleMode.Patrol : AiRoleMode.Waypoint);

            // Desbloquear trenes y desconectar conectores antes de iniciar cualquier vuelo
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

            ai.Flight.Enabled = true;
            ai.Flight.SpeedLimit = MathHelper.Clamp(speedLimit, 1f, 100f);
            ai.Flight.CollisionAvoidance = collisionAvoidance;
            ai.Flight.PrecisionMode = precisionMode;
            ai.Flight.AlignToPGravity = true;
            float safeMinAlt = minAltitude > 0f ? Math.Max(minAltitude, 150f) : 200f;
            if (ai.Flight.GetProperty("MinimalMinAltitude") != null)
                ai.Flight.SetValueFloat("MinimalMinAltitude", 0f);

            List<MyWaypointInfo> waypointsToLoad;
            if (customWaypoints != null)
                waypointsToLoad = customWaypoints.ToList();
            else if (!loopPatrol && collisionAvoidance && !precisionMode)
                waypointsToLoad = BuildSafePlanetPath(grid.WorldMatrix.Translation, worldTarget, label, safeMinAlt);
            else
                waypointsToLoad = new List<MyWaypointInfo> { new MyWaypointInfo(label, worldTarget) };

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

                    if (!loopPatrol)
                    {
                        _activeNativeFlight = new ActiveNativeFlight
                        {
                            GridId = grid.EntityId,
                            GridName = grid.DisplayName,
                            Mode = flightModeTag,
                            Label = label,
                            FinalTargetPos = waypointsToLoad.Last().Coords,
                            StartedUtc = DateTime.UtcNow,
                            DockFinalPhaseEntered = false
                        };
                    }
                    else
                    {
                        _activeNativeFlight = null;
                    }

                    Dbg($"[NativeAI] Ruta activa ({flightModeTag}) -> '{label}' ({waypointsToLoad.Count} waypoints)");
                    return true;
                }
            }

            error = "No se pudo acceder al componente interno de AI Recorder";
            return false;
        }

        /// <summary>
        /// Supervisa directamente el estado de AI Recorder en el plugin sin depender de radios duplicados en el PB.
        /// </summary>
        private void ProcessNativeAiFlightMonitor()
        {
            if (_activeNativeFlight == null) return;

            var grid = MyEntities.GetEntityById(_activeNativeFlight.GridId) as MyCubeGrid;
            if (grid == null)
            {
                _activeNativeFlight = null;
                return;
            }

            // Esperar al menos 1.2s desde el inicio para que AI Recorder arranque Play
            if ((DateTime.UtcNow - _activeNativeFlight.StartedUtc).TotalSeconds < 1.2)
                return;

            var blocks = GetConstructBlocks(grid).ToList();
            var ai = new NativeAiCluster(blocks);
            if (ai.Flight == null || ai.Recorder == null)
            {
                _activeNativeFlight = null;
                return;
            }

            // Regulador dinámico de velocidad según proximidad al suelo o estructuras
            var shipPos = grid.WorldMatrix.Translation;
            double minClearance = 999.0;

            var planet = MyGamePruningStructure.GetClosestPlanet(shipPos);
            if (planet != null)
            {
                var surfPt = planet.GetClosestSurfacePointGlobal(ref shipPos);
                double alt = Vector3D.Distance(shipPos, surfPt);
                if (alt < minClearance) minClearance = alt;
            }

            var sphere = new BoundingSphereD(shipPos, 60.0);
            var nearbyEnts = new List<VRage.Game.Entity.MyEntity>();
            MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref sphere, nearbyEnts);
            foreach (var ent in nearbyEnts)
            {
                if (!(ent is MyCubeGrid otherGrid) || otherGrid == grid) continue;
                if (MyCubeGridGroups.Static?.Mechanical?.GetGroup(grid)?.Nodes.Any(n => n.NodeData == otherGrid) == true)
                    continue;

                double dBox = otherGrid.PositionComp.WorldAABB.Distance(shipPos);
                if (dBox < minClearance) minClearance = dBox;
            }

            var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

            if (_activeNativeFlight.Mode == "DOCK")
            {
                var myConn = blocks.OfType<Sandbox.ModAPI.IMyShipConnector>().FirstOrDefault(c => c.IsFunctional);
                if (myConn == null)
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

                // Coordenada real de la cara del conector destino (guardada en FinalTargetPos)
                Vector3D targetConnSurface = _activeNativeFlight.FinalTargetPos;
                double distToConn = Vector3D.Distance(myConn.GetPosition(), targetConnSurface);

                if (!_activeNativeFlight.DockFinalPhaseEntered && distToConn <= 18.0)
                {
                    _activeNativeFlight.DockFinalPhaseEntered = true;

                    Vector3D liveOffset = ai.Flight.WorldMatrix.Translation - myConn.WorldMatrix.Translation;
                    Vector3D exactFlightGoal = targetConnSurface + liveOffset;

                    ai.Flight.CollisionAvoidance = false;
                    ai.Flight.AlignToPGravity = false; // Desactiva el rebote de altitud mínima contra el suelo planetario
                    ai.Flight.PrecisionMode = true;
                    ai.Flight.SpeedLimit = 2.5f;

                    if (ai.Recorder.Components != null)
                    {
                        foreach (var comp in ai.Recorder.Components)
                        {
                            var cType = comp.GetType();
                            if (!cType.Name.Contains("PathRecorder")) continue;
                            cType.GetMethod("StopPlay", flags)?.Invoke(comp, null);

                            var listMembers = cType.GetMembers(flags)
                                .Where(mem => mem.Name.IndexOf("waypoint", StringComparison.OrdinalIgnoreCase) >= 0);
                            foreach (var mem in listMembers)
                            {
                                object val = (mem as PropertyInfo)?.GetValue(comp) ?? (mem as FieldInfo)?.GetValue(comp);
                                if (val is System.Collections.IList wpList)
                                {
                                    var itemType = val.GetType().GetGenericArguments().FirstOrDefault();
                                    // Crear el waypoint conservando la orientación nivelada de la nave (worldMatrix sin cambio de rotación)
                                    var goalMatrix = grid.WorldMatrix;
                                    goalMatrix.Translation = exactFlightGoal;

                                    object wpObj = null;
                                    if (itemType != null)
                                    {
                                        var cMatStr = itemType.GetConstructor(new[] { typeof(MatrixD), typeof(string) });
                                        wpObj = cMatStr != null
                                            ? cMatStr.Invoke(new object[] { goalMatrix, "DockExact" })
                                            : CreateAutopilotWaypointInstance(itemType, exactFlightGoal, "DockExact", new MyWaypointInfo("DockExact", exactFlightGoal));
                                    }

                                    if (wpObj != null)
                                    {
                                        wpList.Clear();
                                        wpList.Add(wpObj);
                                    }
                                    break;
                                }
                            }

                            cType.GetMethod("Play", flags)?.Invoke(comp, null);
                            break;
                        }
                    }

                    Dbg("[NativeAI] DOCK fase final nativa: CollisionAvoidance=OFF, AlignToPGravity=OFF, matriz nivelada cargada");
                }
                return;
            }
            else
            {
                // En NAVIGATE / MOVE_REL: modular velocidad según cercanía al suelo o estructuras
                if (minClearance < 15.0)
                {
                    ai.Flight.PrecisionMode = true;
                    ai.Flight.SpeedLimit = (float)MathHelper.Clamp(minClearance * 0.6, 3.0, 10.0);
                }
                else if (minClearance < 50.0)
                {
                    ai.Flight.SpeedLimit = (float)MathHelper.Clamp(minClearance * 0.8, 10.0, 45.0);
                }
            }

            // Comprobar si AI Recorder ya terminó su secuencia de waypoints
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
            double tol = _activeNativeFlight.Mode == "MOVE_REL" ? 3.5 : (_activeNativeFlight.Mode == "DOCK" ? 1.5 : 45.0);

            if (!isPlaying || distToEnd <= tol)
            {
                string doneLabel = _activeNativeFlight.Label;
                string mode = _activeNativeFlight.Mode;
                bool hasMoreSteps = _mission != null && _mission.PendingStepJsons.Count > 0;
                _activeNativeFlight = null;
                StopNativeAi(grid);

                // Solo nivelar con el PB si ya no quedan maniobras encadenadas detrás
                if (!hasMoreSteps)
                    SendBatchToPb(new List<string> { "LEVEL" }, grid.DisplayName);

                string msg = mode == "MOVE_REL"
                    ? "Desplazamiento completado."
                    : (mode == "DOCK" ? $"Aproximación a '{doneLabel}' finalizada." : $"Destino '{doneLabel}' alcanzado.");
                OnNativeFlightCompleted(grid, msg);
            }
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
        }
    }
}
