using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities;
using Sandbox.Game.GameSystems;
using Sandbox.ModAPI;
using Sandbox.ModAPI.Interfaces;
using VRage.Game;
using VRage.Game.Entity;
using VRage.ModAPI;
using VRageMath;

namespace ClientPlugin
{
    public partial class Plugin
    {
        // =====================================================================
        // COMBATE AUTONOMO NATIVO (SIN BLOQUES AI VANILLA)
        // Reutiliza: GetConstructBlocks, GetWorkShipComWorld,
        // ApplyServoThrust60Hz (con LiDAR/BlockGuard), ReleaseManualFlightOverrides
        // y SendWatchdogHeartbeat ("HB"/"HB_OFF") del resto del plugin.
        // =====================================================================

        public enum CombatAutonomousMode
        {
            Idle,
            Defensive,
            Aggressive,
            Retreat
        }

        private sealed class CombatShipState
        {
            public long GridId;
            public CombatAutonomousMode Mode = CombatAutonomousMode.Idle;
            public CombatAutonomousMode RequestedMode = CombatAutonomousMode.Defensive;
            public long TargetGridId;
            public long AnchorGridId;
            public Vector3D AnchorPos;
            public Vector3D RetreatPos;
            public double EngageRange = 650.0;
            public double LeashRange = 1200.0;
            public double RetreatHpPct = 0.60;
            public double MaxCombatSpeed = 45.0;
            public double ProjectileSpeed = 400.0;
            public double OrbitSign = 1.0;
            public double PhaseTime;
            public int InitialFunctionalBlocks;
            public Vector3D IntegralVelError;
            public DateTime StartedUtc;
            public DateTime LastScanUtc;
            public DateTime TargetLockedUtc;
            public DateTime LastLogUtc;
            public DateTime LastWatchdogHbUtc;
            public DateTime? NoTargetSinceUtc;
            public bool GunsCurrentlyFiring;
        }

        private readonly ConcurrentDictionary<long, CombatShipState> _combatStates = new();

        public bool IsCombatActive(long gridId)
        {
            return _combatStates.TryGetValue(gridId, out var st) && st.Mode != CombatAutonomousMode.Idle;
        }

        public bool StartCombatAutonomous(
            MyCubeGrid grid,
            string modeName,
            long explicitTargetGridId = 0,
            Vector3D? anchorPos = null,
            long anchorGridId = 0,
            Vector3D? retreatPos = null,
            double engageRange = 650.0,
            double leashRange = 1200.0,
            double retreatHpPct = 0.60)
        {
            if (grid == null || grid.Closed) return false;

            var blocks = GetConstructBlocks(grid).ToList();
            if (!blocks.OfType<IMyShipController>().Any(c => c.IsFunctional)) return false;

            string m = (modeName ?? "defensive").Trim().ToLowerInvariant();
            CombatAutonomousMode mode = m switch
            {
                "aggressive" or "agresivo" or "attack" or "atacar" => CombatAutonomousMode.Aggressive,
                "retreat" or "retirada" or "escape" => CombatAutonomousMode.Retreat,
                "idle" or "stop" or "off" => CombatAutonomousMode.Idle,
                _ => CombatAutonomousMode.Defensive
            };

            if (mode == CombatAutonomousMode.Idle)
            {
                StopCombatAutonomous(grid);
                return true;
            }

            Vector3D shipPos = GetWorkShipComWorld(grid);
            int funcCount = Math.Max(1, blocks.Count(b => b.IsFunctional));

            var st = new CombatShipState
            {
                GridId = grid.EntityId,
                Mode = mode,
                RequestedMode = mode == CombatAutonomousMode.Retreat ? CombatAutonomousMode.Defensive : mode,
                TargetGridId = explicitTargetGridId,
                AnchorGridId = anchorGridId,
                AnchorPos = anchorPos ?? shipPos,
                RetreatPos = retreatPos ?? anchorPos ?? shipPos,
                EngageRange = MathHelper.Clamp(engageRange, 150.0, 2000.0),
                LeashRange = MathHelper.Clamp(leashRange, 300.0, 5000.0),
                RetreatHpPct = MathHelper.Clamp(retreatHpPct, 0.10, 0.95),
                InitialFunctionalBlocks = funcCount,
                StartedUtc = DateTime.UtcNow,
                TargetLockedUtc = DateTime.UtcNow,
                LastScanUtc = DateTime.MinValue,
                LastLogUtc = DateTime.MinValue,
                LastWatchdogHbUtc = DateTime.MinValue
            };

            // Si esta nave estaba en vuelo manual normal, soltarlo primero para no pelear por overrides
            _activeFlights.TryRemove(grid.EntityId, out _);
            if (_currentFlightGridId == grid.EntityId) _currentFlightGridId = 0;

            _combatStates[grid.EntityId] = st;
            Dbg($"[combat] '{grid.DisplayName}' -> modo={mode} range={st.EngageRange:0}m leash={st.LeashRange:0}m retreatHp={st.RetreatHpPct * 100:0}%");
            return true;
        }

        public void StopCombatAutonomous(MyCubeGrid grid)
        {
            if (grid == null) return;
            _combatStates.TryRemove(grid.EntityId, out _);
            var blocks = GetConstructBlocks(grid).ToList();
            SetFixedWeaponsFiring(blocks, false);
            ReleaseManualFlightOverrides(blocks, true);
            Dbg($"[combat] '{grid.DisplayName}' detenido -> Idle (dampeners ON).");
        }

        /// <summary>
        /// Llamar una vez por tick de simulacion (60 Hz) desde el loop principal del plugin.
        /// </summary>
        public void TickAllCombatShips60Hz()
        {
            if (_combatStates.IsEmpty) return;

            var keys = _combatStates.Keys.ToList();
            foreach (long gridId in keys)
            {
                if (!_combatStates.TryGetValue(gridId, out var st)) continue;
                var grid = MyEntities.GetEntityById(gridId) as MyCubeGrid;
                if (grid == null || grid.Closed || grid.Physics == null)
                {
                    _combatStates.TryRemove(gridId, out _);
                    continue;
                }
                TickCombatShip60Hz(grid, st);
            }
        }

        private void TickCombatShip60Hz(MyCubeGrid grid, CombatShipState st)
        {
            DateTime now = DateTime.UtcNow;
            var blocks = GetConstructBlocks(grid).ToList();
            var ctrl = blocks.OfType<IMyShipController>().FirstOrDefault(c => c.IsFunctional);
            if (ctrl == null)
            {
                StopCombatAutonomous(grid);
                return;
            }

            // Watchdog de vuelo (HB cada 0.5s al PB [AI_CTRL])
            if ((now - st.LastWatchdogHbUtc).TotalSeconds >= 0.5)
            {
                st.LastWatchdogHbUtc = now;
                SendWatchdogHeartbeat(blocks, "HB");
            }

            st.PhaseTime += 1.0 / 60.0;
            Vector3D shipPos = GetWorkShipComWorld(grid);
            Vector3D shipVel = (Vector3D)grid.Physics.LinearVelocity;
            Vector3D grav = MyGravityProviderSystem.CalculateNaturalGravityInPoint(shipPos);
            double gravMag = grav.Length();
            bool hasGrav = gravMag > 0.05;
            Vector3D planetUp = hasGrav ? -grav / gravMag : ctrl.WorldMatrix.Up;

            // Actualizar posicion del ancla si es una grilla aliada/base movil
            if (st.AnchorGridId != 0)
            {
                var anchorGrid = MyEntities.GetEntityById(st.AnchorGridId) as MyCubeGrid;
                if (anchorGrid != null && !anchorGrid.Closed)
                    st.AnchorPos = anchorGrid.PositionComp.WorldAABB.Center;
            }

            // Comprobar criterios de retirada cada tick (~barato sobre blocks)
            if (st.Mode != CombatAutonomousMode.Retreat && ShouldCombatRetreat(blocks, st, hasGrav, out string retreatReason))
            {
                st.Mode = CombatAutonomousMode.Retreat;
                SetFixedWeaponsFiring(blocks, false);
                st.GunsCurrentlyFiring = false;
                Dbg($"[combat] '{grid.DisplayName}' -> RETREAT ({retreatReason})");
            }

            // Escanear amenazas cada 200 ms (o si perdimos el blanco actual)
            MyCubeGrid target = st.TargetGridId != 0 ? MyEntities.GetEntityById(st.TargetGridId) as MyCubeGrid : null;
            bool targetInvalid = target == null || target.Closed || target.Physics == null;
            if (targetInvalid || (now - st.LastScanUtc).TotalSeconds >= 0.20)
            {
                st.LastScanUtc = now;
                double scanRange = st.Mode == CombatAutonomousMode.Aggressive ? 4500.0 : 2500.0;
                long found = FindBestCombatTarget(grid, shipPos, scanRange, st.TargetGridId, st.TargetLockedUtc, now);
                if (found != 0 && found != st.TargetGridId)
                {
                    st.TargetGridId = found;
                    st.TargetLockedUtc = now;
                    st.NoTargetSinceUtc = null;
                    target = MyEntities.GetEntityById(found) as MyCubeGrid;
                }
                else if (found == 0 && targetInvalid)
                {
                    st.TargetGridId = 0;
                    target = null;
                    if (!st.NoTargetSinceUtc.HasValue) st.NoTargetSinceUtc = now;
                }
                else if (found != 0)
                {
                    st.NoTargetSinceUtc = null;
                }
            }

            // === MODO RETIRADA ===
            if (st.Mode == CombatAutonomousMode.Retreat)
            {
                SetFixedWeaponsFiring(blocks, false);
                st.GunsCurrentlyFiring = false;

                Vector3D toSafe = st.RetreatPos - shipPos;
                double safeDist = toSafe.Length();
                Vector3D desiredVel = Vector3D.Zero;
                if (safeDist > 40.0)
                {
                    Vector3D dir = toSafe / safeDist;
                    // Si hay amenaza detras, empujar un poco en contra tambien
                    if (target != null && !target.Closed)
                    {
                        Vector3D away = shipPos - target.PositionComp.WorldAABB.Center;
                        if (away.LengthSquared() > 1.0)
                            dir = Vector3D.Normalize(dir * 0.75 + Vector3D.Normalize(away) * 0.25);
                    }
                    double spd = MathHelper.Clamp(safeDist * 0.6, 5.0, Math.Max(45.0, st.MaxCombatSpeed));
                    desiredVel = dir * spd;
                }
                else
                {
                    StopCombatAutonomous(grid);
                    return;
                }

                desiredVel = ApplyCombatTerrainFloor(shipPos, desiredVel, grav, planetUp, hasGrav);
                Vector3D faceDir = desiredVel.LengthSquared() > 4.0 ? Vector3D.Normalize(desiredVel) : ctrl.WorldMatrix.Forward;
                ApplyCombatGyroAim60Hz(grid, blocks, ctrl.WorldMatrix.Forward, faceDir, planetUp, hasGrav);
                ApplyServoThrust60Hz(grid, ctrl, blocks, desiredVel, grav, ref st.IntegralVelError);
                return;
            }

            // === SIN BLANCO: mantener ancla / volver a guardia ===
            if (target == null || target.Closed)
            {
                if (st.GunsCurrentlyFiring)
                {
                    SetFixedWeaponsFiring(blocks, false);
                    st.GunsCurrentlyFiring = false;
                }

                Vector3D toAnchor = st.AnchorPos - shipPos;
                double anchorDist = toAnchor.Length();
                Vector3D holdVel = anchorDist > 25.0
                    ? (toAnchor / anchorDist) * MathHelper.Clamp(anchorDist * 0.5, 2.0, 20.0)
                    : Vector3D.Zero;
                holdVel = ApplyCombatTerrainFloor(shipPos, holdVel, grav, planetUp, hasGrav);
                ApplyCombatGyroAim60Hz(grid, blocks, ctrl.WorldMatrix.Forward, hasGrav ? Vector3D.Normalize(Vector3D.Reject(ctrl.WorldMatrix.Forward, planetUp)) : ctrl.WorldMatrix.Forward, planetUp, hasGrav);
                ApplyServoThrust60Hz(grid, ctrl, blocks, holdVel, grav, ref st.IntegralVelError);
                return;
            }

            // === COMBATE ACTIVO (DEFENSIVE / AGGRESSIVE) ===
            Vector3D tgtPos = target.PositionComp.WorldAABB.Center;
            Vector3D tgtVel = target.Physics != null ? (Vector3D)target.Physics.LinearVelocity : Vector3D.Zero;
            Vector3D toTgt = tgtPos - shipPos;
            double tgtDist = toTgt.Length();
            if (tgtDist < 1.0) tgtDist = 1.0;
            Vector3D tgtDir = toTgt / tgtDist;

            // Apuntado de armas fijas usando posicion real del grupo de armas + prediccion balistica
            ComputeFixedWeaponGroup(blocks, out Vector3D gunOrigin, out Vector3D gunFwd, out int fixedGunCount);
            if (fixedGunCount == 0)
            {
                gunOrigin = shipPos;
                gunFwd = ctrl.WorldMatrix.Forward;
            }

            Vector3D aimPt = ComputeBallisticLeadPoint(gunOrigin, shipVel, tgtPos, tgtVel, st.ProjectileSpeed);
            Vector3D toAim = aimPt - gunOrigin;
            double aimDist = toAim.Length();
            Vector3D aimDir = aimDist > 1.0 ? toAim / aimDist : tgtDir;
            double aimDot = Vector3D.Dot(gunFwd, aimDir);

            // Disparo solo con cono cerrado (~10 grados) y dentro de alcance
            bool wantFire = fixedGunCount > 0
                && aimDist <= st.EngageRange * 1.15
                && aimDot >= 0.985;
            if (wantFire != st.GunsCurrentlyFiring)
            {
                SetFixedWeaponsFiring(blocks, wantFire);
                st.GunsCurrentlyFiring = wantFire;
            }

            // Rotacion de giroscopios para alinear la proa/armas al punto predicho
            ApplyCombatGyroAim60Hz(grid, blocks, gunFwd, aimDir, planetUp, hasGrav);

            // Vector de movimiento segun modo
            Vector3D right = Vector3D.Cross(tgtDir, planetUp);
            if (right.LengthSquared() < 0.01) right = ctrl.WorldMatrix.Right;
            else right = Vector3D.Normalize(right);
            Vector3D up = Vector3D.Normalize(Vector3D.Cross(right, tgtDir));

            // Alternar lado de orbita cada ~12s para dificultar el traqueo enemigo
            double orbitSign = ((int)(st.PhaseTime / 12.0) % 2 == 0) ? st.OrbitSign : -st.OrbitSign;
            double weave = Math.Sin(st.PhaseTime * 0.65) * 6.0;

            Vector3D desiredCombatVel;
            if (st.Mode == CombatAutonomousMode.Defensive)
            {
                double distFromAnchor = Vector3D.Distance(shipPos, st.AnchorPos);
                double tgtFromAnchor = Vector3D.Distance(tgtPos, st.AnchorPos);
                if (distFromAnchor > st.LeashRange || tgtFromAnchor > st.LeashRange * 1.15)
                {
                    // Regresar dentro de la correa defensiva sin dejar de apuntar a la amenaza
                    Vector3D toAnchor = st.AnchorPos - shipPos;
                    double ad = toAnchor.Length();
                    desiredCombatVel = ad > 15.0 ? (toAnchor / ad) * MathHelper.Clamp(ad * 0.6, 4.0, st.MaxCombatSpeed) : Vector3D.Zero;
                }
                else
                {
                    double radial = 0.0;
                    if (tgtDist > st.EngageRange * 1.10) radial = MathHelper.Clamp((tgtDist - st.EngageRange) * 0.35, 5.0, 22.0);
                    else if (tgtDist < st.EngageRange * 0.70) radial = -MathHelper.Clamp((st.EngageRange - tgtDist) * 0.35, 5.0, 18.0);
                    desiredCombatVel = tgtDir * radial + right * (orbitSign * 14.0) + up * weave;
                }
            }
            else // Aggressive
            {
                double radial = 0.0;
                if (tgtDist > st.EngageRange * 1.05) radial = MathHelper.Clamp((tgtDist - st.EngageRange) * 0.55, 8.0, st.MaxCombatSpeed);
                else if (tgtDist < st.EngageRange * 0.65) radial = -MathHelper.Clamp((st.EngageRange - tgtDist) * 0.45, 6.0, 22.0);
                desiredCombatVel = tgtDir * radial + right * (orbitSign * 18.0) + up * (weave * 1.3);
            }

            if (desiredCombatVel.Length() > st.MaxCombatSpeed)
                desiredCombatVel = Vector3D.Normalize(desiredCombatVel) * st.MaxCombatSpeed;

            desiredCombatVel = ApplyCombatTerrainFloor(shipPos, desiredCombatVel, grav, planetUp, hasGrav);
            ApplyServoThrust60Hz(grid, ctrl, blocks, desiredCombatVel, grav, ref st.IntegralVelError);

            if ((now - st.LastLogUtc).TotalSeconds >= 2.5)
            {
                st.LastLogUtc = now;
                Dbg($"[combat-tel] '{grid.DisplayName}' mode={st.Mode} tgt='{target.DisplayName}' dist={tgtDist:0.0}m aimDot={aimDot:0.000} fire={(wantFire ? 1 : 0)} guns={fixedGunCount} spd={shipVel.Length():0.0}m/s");
            }
        }

        private static bool ShouldCombatRetreat(List<MyCubeBlock> blocks, CombatShipState st, bool hasGrav, out string reason)
        {
            reason = "";
            int funcNow = blocks.Count(b => b.IsFunctional);
            if (st.InitialFunctionalBlocks > 0 && (double)funcNow / st.InitialFunctionalBlocks < st.RetreatHpPct)
            {
                reason = $"bloques funcionales {funcNow}/{st.InitialFunctionalBlocks}";
                return true;
            }

            bool hasWeapon = blocks.OfType<IMyUserControllableGun>().Any(g => g.IsFunctional);
            if (!hasWeapon)
            {
                reason = "sin armas funcionales";
                return true;
            }

            var bats = blocks.OfType<IMyBatteryBlock>().Where(b => b.IsFunctional).ToList();
            if (bats.Count > 0)
            {
                double maxE = bats.Sum(b => b.MaxStoredPower);
                double curE = bats.Sum(b => b.CurrentStoredPower);
                bool hasReactor = blocks.OfType<IMyReactor>().Any(r => r.IsFunctional && r.Enabled);
                if (!hasReactor && maxE > 0.01 && (curE / maxE) < 0.15)
                {
                    reason = $"bateria baja ({curE / maxE * 100:0}%)";
                    return true;
                }
            }

            if (hasGrav)
            {
                var hydroTanks = blocks.OfType<IMyGasTank>().Where(t => t.IsFunctional && t.BlockDefinition.SubtypeId.Contains("Hydrogen")).ToList();
                var elecThrust = blocks.OfType<IMyThrust>().Any(t => t.IsFunctional && !t.BlockDefinition.SubtypeId.Contains("Hydrogen"));
                if (!elecThrust && hydroTanks.Count > 0 && hydroTanks.Average(t => t.FilledRatio) < 0.15)
                {
                    reason = "hidrogeno bajo (<15%)";
                    return true;
                }
            }

            return false;
        }

        private long FindBestCombatTarget(MyCubeGrid selfGrid, Vector3D shipPos, double maxRange, long currentTargetId, DateTime lockedUtc, DateTime now)
        {
            long playerId = MyAPIGateway.Session?.Player?.IdentityId ?? 0;
            if (playerId == 0) return currentTargetId;

            // Histeresis de 4s si el blanco actual sigue vivo y en rango
            if (currentTargetId != 0 && (now - lockedUtc).TotalSeconds < 4.0)
            {
                var cur = MyEntities.GetEntityById(currentTargetId) as MyCubeGrid;
                if (cur != null && !cur.Closed && cur.Physics != null && Vector3D.Distance(shipPos, cur.PositionComp.WorldAABB.Center) <= maxRange)
                    return currentTargetId;
            }

            double bestScore = double.MaxValue;
            long bestId = 0;
            var entities = new HashSet<IMyEntity>();
            MyAPIGateway.Entities.GetEntities(entities);

            foreach (var ent in entities)
            {
                var g = ent as MyCubeGrid;
                if (g == null || g.Closed || g.Physics == null || g.EntityId == selfGrid.EntityId) continue;
                if (selfGrid.IsSameConstructAs(g)) continue;

                double d = Vector3D.Distance(shipPos, g.PositionComp.WorldAABB.Center);
                if (d > maxRange) continue;

                var fat = g.GetFatBlocks<MyCubeBlock>();
                bool isEnemy = false;
                bool hasWeapons = false;
                foreach (var b in fat)
                {
                    if (!isEnemy && b.OwnerId != 0 && b.GetUserRelationToOwner(playerId) == MyRelationsBetweenPlayerAndBlock.Enemies)
                        isEnemy = true;
                    if (!hasWeapons && b is IMyUserControllableGun gun && gun.IsFunctional)
                        hasWeapons = true;
                    if (isEnemy && hasWeapons) break;
                }

                if (!isEnemy) continue;
                double score = hasWeapons ? d : d + 1500.0; // Priorizar enemigos armados
                if (score < bestScore)
                {
                    bestScore = score;
                    bestId = g.EntityId;
                }
            }

            return bestId;
        }

        private static void ComputeFixedWeaponGroup(List<MyCubeBlock> blocks, out Vector3D avgOrigin, out Vector3D avgFwd, out int count)
        {
            avgOrigin = Vector3D.Zero;
            avgFwd = Vector3D.Zero;
            count = 0;

            foreach (var gun in blocks.OfType<IMyUserControllableGun>())
            {
                if (gun == null || !gun.IsFunctional) continue;
                if (gun is IMyLargeTurretBase) continue; // Las torretas se auto-apuntan solas

                var mb = gun as MyCubeBlock;
                double halfZ = mb?.PositionComp?.LocalAABB.HalfExtents.Z ?? 0.5;
                Vector3D muzzle = gun.WorldMatrix.Translation + gun.WorldMatrix.Forward * halfZ;
                avgOrigin += muzzle;
                avgFwd += gun.WorldMatrix.Forward;
                count++;
            }

            if (count > 0)
            {
                avgOrigin /= count;
                avgFwd = avgFwd.LengthSquared() > 1e-6 ? Vector3D.Normalize(avgFwd) : Vector3D.Forward;
            }
        }

        private static Vector3D ComputeBallisticLeadPoint(Vector3D gunOrigin, Vector3D shipVel, Vector3D tgtPos, Vector3D tgtVel, double projSpeed)
        {
            double ps = Math.Max(100.0, projSpeed);
            Vector3D relVel = tgtVel - shipVel;
            Vector3D aim = tgtPos;
            for (int i = 0; i < 2; i++)
            {
                double dist = Vector3D.Distance(gunOrigin, aim);
                double t = MathHelper.Clamp(dist / ps, 0.0, 5.0);
                aim = tgtPos + relVel * t;
            }
            return aim;
        }

        private static void SetFixedWeaponsFiring(List<MyCubeBlock> blocks, bool fire)
        {
            string actionName = fire ? "Shoot_On" : "Shoot_Off";
            foreach (var gun in blocks.OfType<IMyUserControllableGun>())
            {
                if (gun == null || !gun.IsFunctional) continue;
                if (gun is IMyLargeTurretBase) continue;
                var termAct = gun.GetActionWithName(actionName);
                termAct?.Apply(gun);
            }
        }

        private static void ApplyCombatGyroAim60Hz(MyCubeGrid grid, List<MyCubeBlock> blocks, Vector3D currentFwd, Vector3D wantFwd, Vector3D planetUp, bool hasGrav)
        {
            var gyros = blocks.OfType<IMyGyro>().Where(g => g.IsFunctional).ToList();
            if (gyros.Count == 0 || wantFwd.LengthSquared() < 0.01) return;

            Vector3D f = Vector3D.Normalize(currentFwd);
            Vector3D w = Vector3D.Normalize(wantFwd);
            Vector3D rotAxisWorld = Vector3D.Cross(f, w);
            double sinA = rotAxisWorld.Length();
            double cosA = MathHelper.Clamp(Vector3D.Dot(f, w), -1.0, 1.0);
            double angle = Math.Atan2(sinA, cosA);

            Vector3D angVelCmd = Vector3D.Zero;
            if (sinA > 1e-4)
                angVelCmd += (rotAxisWorld / sinA) * MathHelper.Clamp(angle * 2.8, -2.5, 2.5);

            // Roll suave hacia arriba del planeta en gravedad (si no estamos mirando casi vertical)
            if (hasGrav && Math.Abs(Vector3D.Dot(f, planetUp)) < 0.90)
            {
                Vector3D curUp = grid.WorldMatrix.Up;
                Vector3D rollErr = Vector3D.Cross(curUp, planetUp);
                double rollDot = Vector3D.Dot(rollErr, f);
                angVelCmd += f * MathHelper.Clamp(rollDot * 1.6, -1.0, 1.0);
            }

            foreach (var gyro in gyros)
            {
                MatrixD invWm = MatrixD.Transpose(gyro.WorldMatrix);
                Vector3D localCmd = Vector3D.TransformNormal(angVelCmd, invWm);
                gyro.GyroOverride = true;
                gyro.Pitch = (float)MathHelper.Clamp(-localCmd.X, -2.0, 2.0);
                gyro.Yaw = (float)MathHelper.Clamp(-localCmd.Y, -2.0, 2.0);
                gyro.Roll = (float)MathHelper.Clamp(-localCmd.Z, -2.0, 2.0);
            }
        }

        private static Vector3D ApplyCombatTerrainFloor(Vector3D shipPos, Vector3D desiredVel, Vector3D grav, Vector3D planetUp, bool hasGrav)
        {
            if (!hasGrav) return desiredVel;
            var planet = MyGamePruningStructure.GetClosestPlanet(shipPos);
            if (planet == null) return desiredVel;

            Vector3D surf = planet.GetClosestSurfacePointGlobal(ref shipPos);
            double alt = Vector3D.Dot(shipPos - surf, planetUp);
            if (alt < 25.0)
            {
                double vUp = Vector3D.Dot(desiredVel, planetUp);
                double minUp = alt < 15.0 ? 8.0 : 2.0;
                if (vUp < minUp)
                    desiredVel += planetUp * (minUp - vUp);
            }
            return desiredVel;
        }
    }
}