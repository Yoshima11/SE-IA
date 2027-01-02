using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities;
using Sandbox.Game.GameSystems;
using Sandbox.ModAPI;
using Sandbox.ModAPI.Ingame;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRageMath;

namespace ClientPlugin
{
    public partial class Plugin
    {
        // =====================================================================
        // Plugin.WeldNav.cs
        // Navegación local unificada para WELD y GRIND (sin duplicar código):
        // - Reutiliza GetConstructBlocks, CastLidarRay y SetNativeAiWaypoint
        // - Usa bloques reales de superficie de la nave (ShipShape cacheado)
        // - Soporta planeta abierto, cuevas/túneles y asteroides (voxels)
        // - A* 3D + límite de cabeceo dinámico por empuje/peso real
        // =====================================================================

        private sealed class ShipShapeCache
        {
            public long GridId;
            public int BlockCount;
            public DateTime BuiltUtc;
            public List<Vector3D> SurfaceLocalPts = new List<Vector3D>();
            public Vector3D[] AxisExtremesLocal = new Vector3D[6]; // ±X, ±Y, ±Z
            public double BlockRadius;
        }

        private readonly Dictionary<long, ShipShapeCache> _shipShapeCaches = new Dictionary<long, ShipShapeCache>();
        private sealed class ShipNavState
        {
            public DateTime GuardEnvUtc;
            public List<MyCubeGrid> GuardNearbyGrids = new List<MyCubeGrid>();
            public DateTime LastGuardLogUtc = DateTime.MinValue;
            public readonly Dictionary<Vector3I, DateTime> SkippedWorkBlocks = new Dictionary<Vector3I, DateTime>();
            public readonly Dictionary<Vector3I, int> UnreachableFailCount = new Dictionary<Vector3I, int>();
            public Vector3I? ProgressCell;
            public float ProgressIntegrity;
            public DateTime ProgressSinceUtc;
            public int ProgressRetries;
            public bool CloseRangeTimerReset;
            public DateTime LastWorkNavDbgUtc;
            public Vector3D? AvoidFaceNormal;
        }

        private readonly Dictionary<long, ShipNavState> _shipNavStates = new Dictionary<long, ShipNavState>();

        private ShipNavState GetNavState(long gridId)
        {
            if (!_shipNavStates.TryGetValue(gridId, out var st))
            {
                st = new ShipNavState();
                _shipNavStates[gridId] = st;
            }
            return st;
        }

        private Dictionary<Vector3I, DateTime> _skippedWorkBlocks => GetNavState(_currentFlightGridId).SkippedWorkBlocks;
        private Vector3I? _progressCell { get => GetNavState(_currentFlightGridId).ProgressCell; set => GetNavState(_currentFlightGridId).ProgressCell = value; }
        private float _progressIntegrity { get => GetNavState(_currentFlightGridId).ProgressIntegrity; set => GetNavState(_currentFlightGridId).ProgressIntegrity = value; }
        private DateTime _progressSinceUtc { get => GetNavState(_currentFlightGridId).ProgressSinceUtc; set => GetNavState(_currentFlightGridId).ProgressSinceUtc = value; }
        private int _progressRetries { get => GetNavState(_currentFlightGridId).ProgressRetries; set => GetNavState(_currentFlightGridId).ProgressRetries = value; }
        private readonly Dictionary<string, int> _hardCellRetries = new Dictionary<string, int>();
        private Vector3D? _avoidFaceNormal { get => GetNavState(_currentFlightGridId).AvoidFaceNormal; set => GetNavState(_currentFlightGridId).AvoidFaceNormal = value; }

        private sealed class WorkMinHeap
        {
            private readonly List<(Vector3I node, double f)> _items = new List<(Vector3I, double)>();
            public int Count => _items.Count;

            public void Push(Vector3I node, double f)
            {
                _items.Add((node, f));
                int i = _items.Count - 1;
                while (i > 0)
                {
                    int p = (i - 1) / 2;
                    if (_items[p].f <= _items[i].f) break;
                    var tmp = _items[p];
                    _items[p] = _items[i];
                    _items[i] = tmp;
                    i = p;
                }
            }

            public Vector3I Pop()
            {
                var root = _items[0].node;
                int last = _items.Count - 1;
                _items[0] = _items[last];
                _items.RemoveAt(last);
                int i = 0;
                while (true)
                {
                    int l = 2 * i + 1;
                    int r = l + 1;
                    int smallest = i;
                    if (l < _items.Count && _items[l].f < _items[smallest].f) smallest = l;
                    if (r < _items.Count && _items[r].f < _items[smallest].f) smallest = r;
                    if (smallest == i) break;
                    var tmp = _items[i];
                    _items[i] = _items[smallest];
                    _items[smallest] = tmp;
                    i = smallest;
                }
                return root;
            }
        }

        private ShipShapeCache GetOrBuildShipShape(MyCubeGrid droneGrid)
        {
            var slimBlocks = droneGrid.GetBlocks();
            int count = slimBlocks.Count;
            var now = DateTime.UtcNow;

            if (_shipShapeCaches.TryGetValue(droneGrid.EntityId, out var cached) &&
                cached.BlockCount == count &&
                (now - cached.BuiltUtc).TotalSeconds < 2.0)
            {
                return cached;
            }

            var shape = new ShipShapeCache
            {
                GridId = droneGrid.EntityId,
                BlockCount = count,
                BuiltUtc = now,
                BlockRadius = droneGrid.GridSizeEnum == VRage.Game.MyCubeSize.Large ? 1.25 : 0.25
            };

            Vector3D center = droneGrid.PositionComp.WorldAABB.Center;
            var wm = droneGrid.WorldMatrix;
            Vector3I[] dirs = {
                Vector3I.Right, Vector3I.Left,
                Vector3I.Up, Vector3I.Down,
                Vector3I.Forward, Vector3I.Backward
            };

            double maxPx = 0, maxNx = 0, maxPy = 0, maxNy = 0, maxPz = 0, maxNz = 0;
            // Si una nave es muy grande (>120 bloques de superficie), submuestreamos para mantener A* veloz
            var rawSurface = new List<Vector3D>();

            var extremePts = new Vector3D[6];
            var hasExtreme = new bool[6];
            void AddSampleCell(Vector3I cellPos)
            {
                Vector3D wPos = droneGrid.GridIntegerToWorld(cellPos);
                Vector3D rel = wPos - center;
                var loc = new Vector3D(
                    Vector3D.Dot(rel, wm.Right),
                    Vector3D.Dot(rel, wm.Up),
                    Vector3D.Dot(rel, wm.Forward));
                rawSurface.Add(loc);

                if (!hasExtreme[0] || loc.X > maxPx) { maxPx = loc.X; extremePts[0] = loc; hasExtreme[0] = true; }
                if (!hasExtreme[1] || loc.X < maxNx) { maxNx = loc.X; extremePts[1] = loc; hasExtreme[1] = true; }
                if (!hasExtreme[2] || loc.Y > maxPy) { maxPy = loc.Y; extremePts[2] = loc; hasExtreme[2] = true; }
                if (!hasExtreme[3] || loc.Y < maxNy) { maxNy = loc.Y; extremePts[3] = loc; hasExtreme[3] = true; }
                if (!hasExtreme[4] || loc.Z > maxPz) { maxPz = loc.Z; extremePts[4] = loc; hasExtreme[4] = true; }
                if (!hasExtreme[5] || loc.Z < maxNz) { maxNz = loc.Z; extremePts[5] = loc; hasExtreme[5] = true; }
            }

            var seenCells = new HashSet<Vector3I>();
            foreach (var slim in slimBlocks)
            {
                var mn = slim.Min;
                var mx = slim.Max;
                bool isMultiCell = mn != mx;
                if (isMultiCell)
                {
                    // Incluir las 8 esquinas reales de bloques multicelda (soldadores, amoladoras, taladros, propulsores grandes, cabinas)
                    int[] xs = { mn.X, mx.X };
                    int[] ys = { mn.Y, mx.Y };
                    int[] zs = { mn.Z, mx.Z };
                    for (int xi = 0; xi < 2; xi++)
                    for (int yi = 0; yi < 2; yi++)
                    for (int zi = 0; zi < 2; zi++)
                    {
                        var corner = new Vector3I(xs[xi], ys[yi], zs[zi]);
                        if (seenCells.Add(corner))
                            AddSampleCell(corner);
                    }
                    continue;
                }

                bool isSurface = false;
                for (int i = 0; i < dirs.Length; i++)
                {
                    if (droneGrid.GetCubeBlock(slim.Position + dirs[i]) == null)
                    {
                        isSurface = true;
                        break;
                    }
                }
                if (!isSurface) continue;
                if (seenCells.Add(slim.Position))
                    AddSampleCell(slim.Position);
            }

            // Conservar SIEMPRE los 6 puntos extremos (puntas de soldadores/amoladoras/alas) antes de submuestrear
            for (int e = 0; e < 6; e++)
            {
                if (hasExtreme[e] && !shape.SurfaceLocalPts.Contains(extremePts[e]))
                    shape.SurfaceLocalPts.Add(extremePts[e]);
            }
            int stride = rawSurface.Count > 64 ? (int)Math.Ceiling(rawSurface.Count / 64.0) : 1;
            for (int i = 0; i < rawSurface.Count; i += stride)
            {
                var pt = rawSurface[i];
                if (!shape.SurfaceLocalPts.Contains(pt))
                    shape.SurfaceLocalPts.Add(pt);
            }

            if (shape.SurfaceLocalPts.Count == 0)
                shape.SurfaceLocalPts.Add(Vector3D.Zero);

            shape.AxisExtremesLocal[0] = new Vector3D(maxPx + shape.BlockRadius, 0, 0);
            shape.AxisExtremesLocal[1] = new Vector3D(maxNx - shape.BlockRadius, 0, 0);
            shape.AxisExtremesLocal[2] = new Vector3D(0, maxPy + shape.BlockRadius, 0);
            shape.AxisExtremesLocal[3] = new Vector3D(0, maxNy - shape.BlockRadius, 0);
            shape.AxisExtremesLocal[4] = new Vector3D(0, 0, maxPz + shape.BlockRadius);
            shape.AxisExtremesLocal[5] = new Vector3D(0, 0, maxNz - shape.BlockRadius);

            _shipShapeCaches[droneGrid.EntityId] = shape;
            return shape;
        }

        private static double ComputeWorkMaxSinTilt(MyCubeGrid droneGrid, Vector3D grav, Vector3D planetUp)
        {
            double gravMag = grav.Length();
            if (gravMag < 0.01) return 1.0;

            double massKg = Math.Max(500.0, droneGrid.Physics?.Mass ?? 1000.0);
            double maxUpThrust = 0.0;
            foreach (var t in GetConstructBlocks(droneGrid).OfType<Sandbox.ModAPI.IMyThrust>())
            {
                if (!t.IsFunctional || t.MaxEffectiveThrust <= 1.0f) continue;
                double align = Vector3D.Dot(t.WorldMatrix.Backward, planetUp);
                if (align > 0.0) maxUpThrust += t.MaxEffectiveThrust * align;
            }

            double weightN = massKg * gravMag;
            // Reserva mínima de 15 % de sustentación vertical (tope dinámico hasta ±45°)
            double minCos = MathHelper.Clamp((weightN * 1.15) / Math.Max(1.0, maxUpThrust), 0.707, 1.0);
            return Math.Sqrt(Math.Max(0.0, 1.0 - minCos * minCos));
        }

        private static Vector3D ClampWorkForward(Vector3D dir, bool hasGrav, Vector3D planetUp, double maxSinTilt, Vector3D fallbackFwd)
        {
            if (dir.LengthSquared() < 0.0001) return fallbackFwd;
            dir.Normalize();
            if (!hasGrav) return dir;

            double vert = Vector3D.Dot(dir, planetUp);
            Vector3D horiz = dir - planetUp * vert;
            if (horiz.LengthSquared() < 0.001)
            {
                Vector3D flat = fallbackFwd - planetUp * Vector3D.Dot(fallbackFwd, planetUp);
                return flat.LengthSquared() > 0.001 ? Vector3D.Normalize(flat) : fallbackFwd;
            }
            horiz.Normalize();
            double cVert = MathHelper.Clamp(vert, -maxSinTilt, maxSinTilt);
            double hScale = Math.Sqrt(Math.Max(0.0, 1.0 - cVert * cVert));
            return Vector3D.Normalize(horiz * hScale + planetUp * cVert);
        }

        private static bool GetWorkToolLocalOffset(MyCubeGrid droneGrid, Vector3D aimTarget, bool isWeld, out Vector3D toolOffsetLocal)
        {
            Vector3D shipCenter = droneGrid.PositionComp.WorldAABB.Center;
            Vector3D toolHead = shipCenter;
            bool found = false;

            if (isWeld)
            {
                var w = GetConstructBlocks(droneGrid).OfType<Sandbox.ModAPI.IMyShipWelder>()
                    .Where(x => x.IsFunctional)
                    .OrderBy(x => Vector3D.DistanceSquared(x.WorldMatrix.Translation, aimTarget))
                    .FirstOrDefault();
                if (w != null)
                {
                    toolHead = w.WorldMatrix.Translation + w.WorldMatrix.Forward * w.PositionComp.LocalAABB.HalfExtents.Z;
                    found = true;
                }
            }
            else
            {
                var g = GetConstructBlocks(droneGrid).OfType<Sandbox.ModAPI.IMyShipGrinder>()
                    .Where(x => x.IsFunctional)
                    .OrderBy(x => Vector3D.DistanceSquared(x.WorldMatrix.Translation, aimTarget))
                    .FirstOrDefault();
                if (g != null)
                {
                    toolHead = g.WorldMatrix.Translation + g.WorldMatrix.Forward * g.PositionComp.LocalAABB.HalfExtents.Z;
                    found = true;
                }
            }

            Vector3D worldOffset = toolHead - shipCenter;
            var wm = droneGrid.WorldMatrix;
            toolOffsetLocal = new Vector3D(
                Vector3D.Dot(worldOffset, wm.Right),
                Vector3D.Dot(worldOffset, wm.Up),
                Vector3D.Dot(worldOffset, wm.Forward));
            return found;
        }

        private static bool GetDrillLocalOffset(MyCubeGrid droneGrid, out Vector3D toolOffsetLocal, out Vector3D drillFwdWorld)
        {
            var prof = ComputeDrillProfile(droneGrid);
            toolOffsetLocal = prof.DrillOffsetLocal;
            drillFwdWorld = prof.DrillForwardWorld;
            return prof.HasDrills;
        }

        private static bool IsVoxelHit(MyCubeGrid droneGrid, List<Sandbox.ModAPI.IMyCameraBlock> cams, Vector3D origin, Vector3D dir, double range)
        {
            Vector3D hit = CastLidarRay(droneGrid, cams, origin, dir, range, out long hitId);
            if (hit == Vector3D.Zero || hitId == 0) return false;
            var ent = MyEntities.GetEntityById(hitId);
            return ent is MyVoxelBase;
        }

        private static string _lastClearFailKind = "";
        private static string _lastClearFailDetail = "";

        private static bool IsShipShapeClear(
            MyCubeGrid droneGrid,
            ShipShapeCache shape,
            List<Sandbox.ModAPI.IMyCameraBlock> cams,
            Vector3D centerPos,
            Vector3D fwd,
            Vector3D planetUp,
            double blockMargin,
            List<MyCubeGrid> nearbyGrids,
            MyPlanet planet,
            bool useOpenSkyGroundCheck,
            bool checkVoxelsWithRays,
            Vector3D fallbackRight)
        {
            Vector3D right = Vector3D.Cross(fwd, planetUp);
            if (right.LengthSquared() < 0.01) right = fallbackRight;
            else right.Normalize();
            Vector3D up = Vector3D.Cross(right, fwd);

            // 1. Colisión exacta por caja orientada real (MyOrientedBoundingBoxD) contra bloques cercanos (sin huecos entre puntos)
            MatrixD shipOrient = MatrixD.CreateWorld(Vector3D.Zero, fwd, up);
            Quaternion shipRot;
            Quaternion.CreateFromRotationMatrix(ref shipOrient, out shipRot);
            Vector3D shipHalf = droneGrid.PositionComp.LocalAABB.HalfExtents + new Vector3D(Math.Max(0.0, blockMargin));
            var shipObb = new MyOrientedBoundingBoxD(centerPos, shipHalf, shipRot);
            var obbCorners = new Vector3D[8];
            shipObb.GetCorners(obbCorners, 0);

            for (int g = 0; g < nearbyGrids.Count; g++)
            {
                var ng = nearbyGrids[g];
                if (ng == null || ng.Closed || ng.IsPreview || ng.Physics == null) continue;
                Vector3I mn = new Vector3I(int.MaxValue, int.MaxValue, int.MaxValue);
                Vector3I mx = new Vector3I(int.MinValue, int.MinValue, int.MinValue);
                for (int ci = 0; ci < 8; ci++)
                {
                    Vector3I c = ng.WorldToGridInteger(obbCorners[ci]);
                    mn = Vector3I.Min(mn, c);
                    mx = Vector3I.Max(mx, c);
                }
                if ((long)(mx.X - mn.X + 1) * (mx.Y - mn.Y + 1) * (mx.Z - mn.Z + 1) > 4096)
                    continue;

                double gs = ng.GridSize;
                MatrixD ngMat = ng.WorldMatrix;
                MatrixD ngOrient = ngMat.GetOrientation();
                Quaternion ngRot;
                Quaternion.CreateFromRotationMatrix(ref ngOrient, out ngRot);

                for (int x = mn.X; x <= mx.X; x++)
                for (int y = mn.Y; y <= mx.Y; y++)
                for (int z = mn.Z; z <= mx.Z; z++)
                {
                    var cell = new Vector3I(x, y, z);
                    var slim = ng.GetCubeBlock(cell);
                    if (slim == null || slim.Position != cell) continue;

                    Vector3D bLocalCenter = (new Vector3D(slim.Min) + new Vector3D(slim.Max)) * 0.5 * gs;
                    Vector3D bHalf = (new Vector3D(slim.Max - slim.Min) + Vector3D.One) * 0.5 * gs;
                    Vector3D bWorldCenter = Vector3D.Transform(bLocalCenter, ngMat);
                    var bObb = new MyOrientedBoundingBoxD(bWorldCenter, bHalf, ngRot);
                    if (shipObb.Intersects(ref bObb))
                    {
                        _lastClearFailKind = "grid";
                        _lastClearFailDetail = $"{ng.DisplayName}{cell}";
                        return false;
                    }
                }
            }

            if (useOpenSkyGroundCheck && planet != null)
            {
                for (int ci = 0; ci < 8; ci++)
                {
                    Vector3D probe = obbCorners[ci];
                    Vector3D surf = planet.GetClosestSurfacePointGlobal(ref probe);
                    if (Vector3D.Dot(obbCorners[ci] - surf, planetUp) < 0.0)
                    {
                        _lastClearFailKind = "gnd";
                        _lastClearFailDetail = $"alt={Vector3D.Dot(obbCorners[ci] - surf, planetUp):0.2}m";
                        return false;
                    }
                }
            }

            // 2. En cuevas, túneles o asteroides: rayos físicos reales (reutiliza CastLidarRay)
            if (checkVoxelsWithRays)
            {
                for (int i = 0; i < shape.AxisExtremesLocal.Length; i++)
                {
                    var ext = shape.AxisExtremesLocal[i];
                    Vector3D worldVec = right * ext.X + up * ext.Y + fwd * ext.Z;
                    double len = worldVec.Length();
                    if (len < 0.2) continue;
                    if (IsVoxelHit(droneGrid, cams, centerPos, worldVec / len, len + blockMargin))
                    {
                        _lastClearFailKind = "vox";
                        _lastClearFailDetail = $"axis={i}";
                        return false;
                    }
                }
            }

            return true;
        }

        private bool TryPlanWorkPath3D(
            MyCubeGrid droneGrid,
            MyCubeGrid targetGrid,
            Vector3D blkPos,
            Vector3D preferredNormal,
            bool isWeld,
            out List<MyWaypointInfo> waypoints,
            out Vector3D finalCenterPos,
            out Vector3D insertDir,
            out string reason)
        {
            waypoints = null;
            finalCenterPos = droneGrid.PositionComp.WorldAABB.Center;
            insertDir = -preferredNormal;
            reason = "";

            var shape = GetOrBuildShipShape(droneGrid);
            var cams = GetConstructBlocks(droneGrid).OfType<Sandbox.ModAPI.IMyCameraBlock>().Where(c => c.IsWorking).ToList();

            Vector3D startCenter = droneGrid.PositionComp.WorldAABB.Center;
            Vector3D grav = MyGravityProviderSystem.CalculateNaturalGravityInPoint(blkPos);
            bool hasGrav = grav.LengthSquared() > 0.01;
            Vector3D planetUp = hasGrav ? -Vector3D.Normalize(grav) : droneGrid.WorldMatrix.Up;
            var planet = hasGrav ? MyGamePruningStructure.GetClosestPlanet(blkPos) : null;
            double maxSinTilt = ComputeWorkMaxSinTilt(droneGrid, grav, planetUp);

            // Detectar entorno: cielo abierto en planeta vs cueva/túnel vs espacio/asteroide
            bool insideCave = hasGrav && planet != null && IsVoxelHit(droneGrid, cams, startCenter, planetUp, 25.0);
            bool useOpenSkyGround = hasGrav && planet != null && !insideCave;
            bool checkVoxels = insideCave || !hasGrav;
            string envTag = !hasGrav ? "space" : (insideCave ? "cave" : "open");

            GetWorkToolLocalOffset(droneGrid, blkPos, isWeld, out Vector3D toolOffsetLocal);

            // Ejes locales de la grilla A*
            Vector3D horizRef = blkPos - startCenter;
            horizRef -= planetUp * Vector3D.Dot(horizRef, planetUp);
            Vector3D axisZ = horizRef.LengthSquared() > 0.04 ? Vector3D.Normalize(horizRef) : Vector3D.Cross(planetUp, droneGrid.WorldMatrix.Right);
            if (axisZ.LengthSquared() < 0.01) axisZ = droneGrid.WorldMatrix.Forward;
            axisZ.Normalize();
            Vector3D axisY = planetUp;
            Vector3D axisX = Vector3D.Normalize(Vector3D.Cross(axisY, axisZ));

            double directDist = Vector3D.Distance(startCenter, blkPos);
            double cellSize = directDist <= 26.0 ? 2.0 : (directDist <= 46.0 ? 3.0 : 4.0);
            double marginMeters = 10.0 + droneGrid.PositionComp.LocalAABB.HalfExtents.Length();

            Vector3D ToLocal(Vector3D w)
            {
                Vector3D d = w - startCenter;
                return new Vector3D(Vector3D.Dot(d, axisX), Vector3D.Dot(d, axisY), Vector3D.Dot(d, axisZ));
            }
            Vector3D ToWorld(Vector3D loc) => startCenter + axisX * loc.X + axisY * loc.Y + axisZ * loc.Z;

            Vector3D blkLocal = ToLocal(blkPos);
            int minX = (int)Math.Floor((Math.Min(0.0, blkLocal.X) - marginMeters) / cellSize);
            int maxX = (int)Math.Ceiling((Math.Max(0.0, blkLocal.X) + marginMeters) / cellSize);
            int minY = (int)Math.Floor((Math.Min(0.0, blkLocal.Y) - marginMeters) / cellSize);
            int maxY = (int)Math.Ceiling((Math.Max(0.0, blkLocal.Y) + marginMeters) / cellSize);
            int minZ = (int)Math.Floor((Math.Min(0.0, blkLocal.Z) - marginMeters) / cellSize);
            int maxZ = (int)Math.Ceiling((Math.Max(0.0, blkLocal.Z) + marginMeters) / cellSize);

            int ClampSpan(ref int lo, ref int hi, int maxSpan)
            {
                if (hi - lo + 1 > maxSpan)
                {
                    int mid = (lo + hi) / 2;
                    lo = mid - maxSpan / 2;
                    hi = lo + maxSpan - 1;
                }
                return hi - lo + 1;
            }
            int nx = ClampSpan(ref minX, ref maxX, 26);
            int ny = ClampSpan(ref minY, ref maxY, 22);
            int nz = ClampSpan(ref minZ, ref maxZ, 26);

            Vector3I WorldToCell(Vector3D w)
            {
                Vector3D loc = ToLocal(w);
                return new Vector3I(
                    MathHelper.Clamp((int)Math.Round(loc.X / cellSize), minX, maxX),
                    MathHelper.Clamp((int)Math.Round(loc.Y / cellSize), minY, maxY),
                    MathHelper.Clamp((int)Math.Round(loc.Z / cellSize), minZ, maxZ));
            }
            Vector3D CellToWorld(Vector3I c) => ToWorld(new Vector3D(c.X * cellSize, c.Y * cellSize, c.Z * cellSize));

            Vector3D boxCenter = ToWorld(new Vector3D((minX + maxX) * 0.5 * cellSize, (minY + maxY) * 0.5 * cellSize, (minZ + maxZ) * 0.5 * cellSize));
            double boxRadius = Math.Sqrt(nx * nx + ny * ny + nz * nz) * cellSize * 0.6 + 8.0;
            var searchSphere = new BoundingSphereD(boxCenter, boxRadius);
            var nearbyEnts = new List<MyEntity>();
            MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref searchSphere, nearbyEnts);
            var nearbyGrids = nearbyEnts.OfType<MyCubeGrid>().Where(g => g != droneGrid && !g.IsPreview && g.Physics != null).ToList();
            if (!nearbyGrids.Contains(targetGrid)) nearbyGrids.Add(targetGrid);

            double blockHalf = targetGrid.GridSizeEnum == VRage.Game.MyCubeSize.Large ? 1.25 : 0.25;
            double hullMargin = isWeld ? 0.85 : 0.10;
            Vector3D startFwd = ClampWorkForward(droneGrid.WorldMatrix.Forward, hasGrav, planetUp, maxSinTilt, droneGrid.WorldMatrix.Forward);

            var candidateDirs = new List<Vector3D> { preferredNormal };
            Vector3I[] ortho = {
                Vector3I.Left, Vector3I.Right, Vector3I.Forward, Vector3I.Backward, Vector3I.Up, Vector3I.Down
            };
            foreach (var d in ortho)
            {
                Vector3D wd = Vector3D.TransformNormal((Vector3D)d, targetGrid.WorldMatrix);
                wd.Normalize();
                if (!candidateDirs.Any(e => Vector3D.Dot(e, wd) > 0.9))
                    candidateDirs.Add(wd);
            }

            var diagDirs = new List<Vector3D>();
            Vector3D[] diagLocal = {
                new Vector3D(1, 1, 0), new Vector3D(-1, 1, 0), new Vector3D(0, 1, 1), new Vector3D(0, 1, -1),
                new Vector3D(1, 0, 1), new Vector3D(-1, 0, 1), new Vector3D(1, 0, -1), new Vector3D(-1, 0, -1)
            };
            foreach (var dl in diagLocal)
            {
                Vector3D wd = Vector3D.TransformNormal(dl, targetGrid.WorldMatrix);
                wd.Normalize();
                diagDirs.Add(wd);
            }

            // Probar distancias dentro del alcance real de soldador/amoladora
            // Fase 1 (A*): apuntar SIEMPRE a una zona de staging holgada frente a la cara libre (evita astar_no_path)
            bool isCloserRetry = _progressRetries >= 1;
            if (isWeld && isCloserRetry) hullMargin = Math.Max(0.25, hullMargin * 0.5);
            double[] standoffsStrict = !isWeld
                ? new[] { 0.8, 1.5, 2.2, 3.0 }
                : (isCloserRetry ? new[] { 1.5, 2.0, 2.5, 3.0 } : new[] { 3.5, 4.5, 5.5, 2.5 });
            double[] standoffsTight = !isWeld
                ? new[] { 0.5, 1.0, 1.5, 2.2, 3.0 }
                : (isCloserRetry ? new[] { 1.0, 1.5, 2.0, 2.5, 3.0 } : new[] { 3.5, 4.5, 5.5, 2.5, 2.0, 1.5, 6.0 });
            var goalCandidates = new List<(Vector3I cell, Vector3D center, Vector3D dir, double score)>();
            int losRej = 0, clrRej = 0, clrGrid = 0, clrGnd = 0, clrVox = 0;
            string sampleHit = "";

            void CollectGoalCandidates(bool honorAvoid, List<Vector3D> dirs, double[] stList, double margin)
            {
                foreach (double st in stList)
                {
                    foreach (var dir in dirs)
                    {
                        if (honorAvoid && _avoidFaceNormal.HasValue && Vector3D.Dot(dir, _avoidFaceNormal.Value) > 0.85)
                            continue;
                        Vector3D desiredToolPos = blkPos + dir * (blockHalf + st);
                        Vector3D wantFwd = ClampWorkForward(-dir, hasGrav, planetUp, maxSinTilt, startFwd);
                        Vector3D right = Vector3D.Cross(wantFwd, planetUp);
                        if (right.LengthSquared() < 0.01) right = droneGrid.WorldMatrix.Right;
                        else right.Normalize();
                        Vector3D up = Vector3D.Cross(right, wantFwd);

                        Vector3D toolOffsetWorld = right * toolOffsetLocal.X + up * toolOffsetLocal.Y + wantFwd * toolOffsetLocal.Z;
                        Vector3D estCenter = desiredToolPos - toolOffsetWorld;

                        // Verificar línea de vista despejada entre la punta de la herramienta y el bloque objetivo (no soldar/amolar a través de una pared)
                        Vector3I tgtCell = targetGrid.WorldToGridInteger(blkPos);
                        double losDist = Vector3D.Distance(desiredToolPos, blkPos);
                        int losSteps = Math.Max(2, (int)Math.Ceiling(losDist / (targetGrid.GridSize * 0.5)));
                        bool losBlocked = false;
                        for (int s = 1; s < losSteps; s++)
                        {
                            Vector3D pt = Vector3D.Lerp(desiredToolPos, blkPos, (double)s / losSteps);
                            var sc = targetGrid.WorldToGridInteger(pt);
                            if (sc == tgtCell) continue;
                            if (targetGrid.GetCubeBlock(sc) != null) { losBlocked = true; break; }
                        }
                        if (losBlocked)
                        {
                            losRej++;
                            continue;
                        }

                        _lastClearFailKind = "";
                        _lastClearFailDetail = "";
                        if (!IsShipShapeClear(droneGrid, shape, cams, estCenter, wantFwd, planetUp, margin,
                                nearbyGrids, planet, useOpenSkyGround, checkVoxels, droneGrid.WorldMatrix.Right))
                        {
                            clrRej++;
                            if (_lastClearFailKind == "grid") clrGrid++;
                            else if (_lastClearFailKind == "gnd") clrGnd++;
                            else if (_lastClearFailKind == "vox") clrVox++;
                            if (sampleHit.Length == 0 && _lastClearFailDetail.Length > 0)
                                sampleHit = $"{_lastClearFailKind}:{_lastClearFailDetail}";
                            continue;
                        }

                        goalCandidates.Add((WorldToCell(estCenter), estCenter, dir, Vector3D.Distance(startCenter, estCenter) + st * 1.5));
                    }
                }
            }

            CollectGoalCandidates(honorAvoid: true, candidateDirs, standoffsStrict, hullMargin);
            if (goalCandidates.Count == 0 && _avoidFaceNormal.HasValue)
                CollectGoalCandidates(honorAvoid: false, candidateDirs, standoffsStrict, hullMargin);
            if (goalCandidates.Count == 0)
            {
                double tightMargin = 0.50;
                CollectGoalCandidates(honorAvoid: false, candidateDirs, standoffsTight, tightMargin);
                if (goalCandidates.Count == 0)
                    CollectGoalCandidates(honorAvoid: false, diagDirs, standoffsTight, tightMargin);
            }
            if (goalCandidates.Count == 0)
            {
                double floorMargin = 0.20;
                CollectGoalCandidates(honorAvoid: false, candidateDirs, standoffsTight, floorMargin);
                if (goalCandidates.Count == 0)
                    CollectGoalCandidates(honorAvoid: false, diagDirs, standoffsTight, floorMargin);
            }
            if (goalCandidates.Count == 0)
            {
                double[] standoffsInterior = { 1.5, 2.0, 2.5, 3.0 };
                double interiorMargin = 0.25;
                CollectGoalCandidates(honorAvoid: false, candidateDirs, standoffsInterior, interiorMargin);
                if (goalCandidates.Count == 0)
                    CollectGoalCandidates(honorAvoid: false, diagDirs, standoffsInterior, interiorMargin);
            }
            if (goalCandidates.Count == 0)
            {
                // 4.ª pasada: probar el vector vertical (+Y / -Y) y los 6 ejes rotando startFwd
                // (0°, 90°, 180°, 270°) para orientar la cola lejos de paredes laterales como X=3.
                double[] standoffsYaw = { 1.5, 2.0, 2.5, 3.0, 4.0 };
                double yawMargin = 0.25;
                Vector3D savedStartFwd = startFwd;
                Vector3D[] yawAltDirs = { Vector3D.TransformNormal(savedStartFwd, MatrixD.CreateFromAxisAngle(planetUp, MathHelper.PiOver2)),
                                          -savedStartFwd,
                                          Vector3D.TransformNormal(savedStartFwd, MatrixD.CreateFromAxisAngle(planetUp, -MathHelper.PiOver2)) };
                for (int yi = 0; yi < yawAltDirs.Length && goalCandidates.Count == 0; yi++)
                {
                    Vector3D alt = yawAltDirs[yi];
                    if (alt.LengthSquared() < 0.01) continue;
                    alt.Normalize();
                    startFwd = alt;
                    CollectGoalCandidates(honorAvoid: false, candidateDirs, standoffsYaw, yawMargin);
                }
                startFwd = savedStartFwd;
            }

            if (goalCandidates.Count == 0)
            {
                reason = $"no_clear_goal_pose(env={envTag}, pts={shape.SurfaceLocalPts.Count}, los={losRej}, clr={clrRej}[g={clrGrid},s={clrGnd},v={clrVox},{sampleHit}])";
                return false;
            }

            var bestGoalSet = new Dictionary<Vector3I, (Vector3D center, Vector3D dir)>();
            foreach (var gc in goalCandidates.OrderBy(x => x.score))
            {
                if (!bestGoalSet.ContainsKey(gc.cell))
                    bestGoalSet[gc.cell] = (gc.center, gc.dir);
            }

            var blockedCache = new Dictionary<Vector3I, bool>();
            Vector3I startCell = WorldToCell(startCenter);
            blockedCache[startCell] = false;
            foreach (var k in bestGoalSet.Keys)
                blockedCache[k] = false;

            bool IsBlocked(Vector3I c)
            {
                if (c.X < minX || c.X > maxX || c.Y < minY || c.Y > maxY || c.Z < minZ || c.Z > maxZ)
                    return true;
                if (blockedCache.TryGetValue(c, out bool cached))
                    return cached;
                Vector3D wc = CellToWorld(c);
                bool blocked = !IsShipShapeClear(droneGrid, shape, cams, wc, startFwd, planetUp, hullMargin,
                    nearbyGrids, planet, useOpenSkyGround, checkVoxels, droneGrid.WorldMatrix.Right);
                blockedCache[c] = blocked;
                return blocked;
            }

            var goalKeys = bestGoalSet.Keys.ToList();
            double Heuristic(Vector3I c)
            {
                double bestH = double.MaxValue;
                for (int i = 0; i < goalKeys.Count; i++)
                {
                    var g = goalKeys[i];
                    double h = Math.Abs(c.X - g.X) + Math.Abs(c.Y - g.Y) + Math.Abs(c.Z - g.Z);
                    if (h < bestH) bestH = h;
                }
                return bestH;
            }

            // Si la nave arrancó rozando un bloque y los 6 vecinos inmediatos de startCell están bloqueados,
            // buscar la celda despejada más cercana (r=1..5) para salir primero a espacio libre y desde ahí correr A*.
            Vector3I[] escapeDirs = {
                Vector3I.Up, Vector3I.Right, Vector3I.Left,
                Vector3I.Forward, Vector3I.Backward, Vector3I.Down
            };
            Vector3I effectiveStart = startCell;
            var prePath = new List<Vector3I>();
            bool anyNeighborClear = false;
            for (int i = 0; i < escapeDirs.Length; i++)
            {
                if (!IsBlocked(startCell + escapeDirs[i])) { anyNeighborClear = true; break; }
            }
            if (!anyNeighborClear)
            {
                bool foundEscape = false;
                for (int r = 1; r <= 5 && !foundEscape; r++)
                {
                    for (int dx = -r; dx <= r && !foundEscape; dx++)
                    for (int dy = -r; dy <= r && !foundEscape; dy++)
                    for (int dz = -r; dz <= r && !foundEscape; dz++)
                    {
                        if (Math.Abs(dx) != r && Math.Abs(dy) != r && Math.Abs(dz) != r) continue;
                        var cand = new Vector3I(startCell.X + dx, startCell.Y + dy, startCell.Z + dz);
                        if (cand.X < minX || cand.X > maxX || cand.Y < minY || cand.Y > maxY || cand.Z < minZ || cand.Z > maxZ) continue;
                        if (!IsBlocked(cand))
                        {
                            effectiveStart = cand;
                            prePath.Add(cand);
                            foundEscape = true;
                        }
                    }
                }
            }
            blockedCache[startCell] = false;
            blockedCache[effectiveStart] = false;

            var open = new WorkMinHeap();
            var cameFrom = new Dictionary<Vector3I, Vector3I>();
            var gScore = new Dictionary<Vector3I, double> { [effectiveStart] = 0.0 };
            var closed = new HashSet<Vector3I>();
            open.Push(effectiveStart, Heuristic(effectiveStart));

            Vector3I[] neighbors = {
                Vector3I.Right, Vector3I.Left,
                Vector3I.Up, Vector3I.Down,
                Vector3I.Forward, Vector3I.Backward
            };

            Vector3I? reachedGoal = null;
            int maxIters = 4000;
            int iters = 0;

            while (open.Count > 0 && iters++ < maxIters)
            {
                Vector3I cur = open.Pop();
                if (closed.Contains(cur)) continue;
                if (bestGoalSet.ContainsKey(cur))
                {
                    reachedGoal = cur;
                    break;
                }
                closed.Add(cur);

                double curG = gScore[cur];
                for (int i = 0; i < neighbors.Length; i++)
                {
                    Vector3I nxt = cur + neighbors[i];
                    if (closed.Contains(nxt) || IsBlocked(nxt)) continue;

                    double proxPen = 0.0;
                    for (int pi = 0; pi < neighbors.Length; pi++)
                        if (IsBlocked(nxt + neighbors[pi])) proxPen += 1.5;
                    double tentativeG = curG + 1.0 + proxPen;
                    if (!gScore.TryGetValue(nxt, out double oldG) || tentativeG < oldG)
                    {
                        cameFrom[nxt] = cur;
                        gScore[nxt] = tentativeG;
                        open.Push(nxt, tentativeG + Heuristic(nxt));
                    }
                }
            }

            if (!reachedGoal.HasValue)
            {
                reason = $"astar_no_path(env={envTag}, iters={iters})";
                return false;
            }

            var rawCells = new List<Vector3I>();
            Vector3I step = reachedGoal.Value;
            rawCells.Add(step);
            while (cameFrom.TryGetValue(step, out Vector3I prev))
            {
                step = prev;
                rawCells.Add(step);
            }
            rawCells.Reverse();

            var goalEntry = bestGoalSet[reachedGoal.Value];
            finalCenterPos = goalEntry.center;
            insertDir = -goalEntry.dir;
            string stepTag = isWeld ? "WeldPath" : "GrindPath";
            string endTag = isWeld ? "Soldando" : "Moliendo";

            var simplified = new List<MyWaypointInfo>();
            for (int i = 1; i < rawCells.Count - 1; i++)
            {
                if (rawCells[i] - rawCells[i - 1] == rawCells[i + 1] - rawCells[i]) continue;
                simplified.Add(new MyWaypointInfo(stepTag, CellToWorld(rawCells[i])));
            }
            simplified.Add(new MyWaypointInfo(endTag, finalCenterPos));

            waypoints = simplified;
            reason = $"ok(env={envTag}, {rawCells.Count}->{simplified.Count} wps, pts={shape.SurfaceLocalPts.Count}, cell={cellSize:0.0}m)";
            return true;
        }



        private Vector3D ApplyBlockCollisionGuard60Hz(
            MyCubeGrid droneGrid,
            Vector3D desiredVel,
            ActiveNativeFlight flightState)
        {
            if (flightState == null || desiredVel.LengthSquared() < 0.0025)
                return desiredVel;

            string mode = flightState.Mode ?? "";
            if (flightState.AllowCollision || (mode != "WELD" && mode != "GRIND" && mode != "NAVIGATE" && mode != "DOCK"))
                return desiredVel;

            var now = DateTime.UtcNow;
            Vector3D shipCenter = droneGrid.PositionComp.WorldAABB.Center;
            var guardState = GetNavState(droneGrid.EntityId);
            if ((now - guardState.GuardEnvUtc).TotalSeconds > 0.5)
            {
                guardState.GuardEnvUtc = now;
                var sphere = new BoundingSphereD(shipCenter, Math.Max(22.0, droneGrid.PositionComp.LocalAABB.HalfExtents.Length() + 12.0));
                var ents = new List<MyEntity>();
                MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref sphere, ents);
                guardState.GuardNearbyGrids = ents.OfType<MyCubeGrid>().Where(g => g != droneGrid && !g.IsPreview && g.Physics != null).ToList();
            }

            if (guardState.GuardNearbyGrids.Count == 0)
                return desiredVel;

            double spd = desiredVel.Length();
            Vector3D moveDir = desiredVel / spd;
            double actualSpd = droneGrid.Physics != null ? droneGrid.Physics.LinearVelocity.Length() : 0.0;
            double refGuardSpd = Math.Max(actualSpd, Math.Min(spd, 12.0));
            double lookAhead = ((mode == "WELD" || mode == "GRIND") && flightState.InWorkInsertPhase && spd <= 1.2)
                ? MathHelper.Clamp(0.20 + refGuardSpd * 0.10, 0.20, 0.45)
                : MathHelper.Clamp(1.0 + refGuardSpd * 0.45 + (refGuardSpd * refGuardSpd) / 8.0, 1.2, 12.0);
            double[] probeFracs = lookAhead > 3.0 ? new[] { 0.35, 0.70, 1.00 } : new[] { 0.55, 1.00 };

            var shape = GetOrBuildShipShape(droneGrid);
            var wm = droneGrid.WorldMatrix;
            Vector3D right = wm.Right;
            Vector3D up = wm.Up;
            Vector3D fwd = wm.Forward;
            Vector3D? workBlkPos = flightState.WorkBlockPos;

            for (int pf = 0; pf < probeFracs.Length; pf++)
            {
                Vector3D probeCenter = shipCenter + moveDir * (lookAhead * probeFracs[pf]);
                for (int i = 0; i < shape.SurfaceLocalPts.Count; i++)
                {
                    var loc = shape.SurfaceLocalPts[i];
                    Vector3D samplePt = probeCenter + right * loc.X + up * loc.Y + fwd * loc.Z;

                    for (int g = 0; g < guardState.GuardNearbyGrids.Count; g++)
                    {
                        var ng = guardState.GuardNearbyGrids[g];
                        if (ng == null || ng.Closed || ng.IsPreview || ng.Physics == null) continue;
                        var cell = ng.WorldToGridInteger(samplePt);
                        if (ng.GetCubeBlock(cell) == null) continue;

                        // Si el punto ya estaba rozando el bloque, solo frenar si el movimiento lo ACERCA todavía más.
                        // Si se mueve hacia atrás, arriba o en paralelo (escapando), permitirle salir.
                        Vector3D basePt = shipCenter + right * loc.X + up * loc.Y + fwd * loc.Z;
                        Vector3D blockWorld = ng.GridIntegerToWorld(cell);
                        if (Vector3D.DistanceSquared(samplePt, blockWorld) >= Vector3D.DistanceSquared(basePt, blockWorld))
                            continue;

                        // Permitir acercarse únicamente al bloque objetivo (soldador/amoladora) o a la boca del conector destino (DOCK)
                        if (workBlkPos.HasValue && ng.EntityId == flightState.WorkTargetGridId)
                        {
                            Vector3D hitBlkWorld = ng.GridIntegerToWorld(cell);
                            double ignoreR = ng.GridSizeEnum == VRage.Game.MyCubeSize.Large ? 2.1 : 0.7;
                            if (Vector3D.Distance(hitBlkWorld, workBlkPos.Value) <= ignoreR)
                                continue;
                            if ((mode == "WELD" || mode == "GRIND") && flightState.InWorkInsertPhase &&
                                flightState.WorkInsertDir.HasValue && flightState.WorkInsertDir.Value.LengthSquared() > 0.1)
                            {
                                Vector3D insDir = Vector3D.Normalize(flightState.WorkInsertDir.Value);
                                Vector3D deltaBlk = hitBlkWorld - workBlkPos.Value;
                                double depth = Vector3D.Dot(deltaBlk, insDir);
                                double minDepth = ng.GridSizeEnum == VRage.Game.MyCubeSize.Large ? -0.6 : -0.2;
                                double blkStep = ng.GridSizeEnum == VRage.Game.MyCubeSize.Large ? 2.6 : 0.6;
                                double shipRadW = droneGrid.PositionComp.LocalAABB.HalfExtents.Length();
                                double latSq = (deltaBlk - insDir * depth).LengthSquared();
                                double maxLat = Math.Max(ignoreR, shipRadW + blkStep);
                                if (depth >= minDepth && latSq <= maxLat * maxLat)
                                    continue;
                            }
                        }
                        if (mode == "DOCK" && flightState.AuthorizedContactPos.HasValue)
                        {
                            Vector3D hitBlkWorld = ng.GridIntegerToWorld(cell);
                            double authR = Math.Max(3.0, flightState.AuthorizedContactRadius + 1.5);
                            if (Vector3D.Distance(hitBlkWorld, flightState.AuthorizedContactPos.Value) <= authR)
                                continue;
                        }

                        // Recortar solo la componente de velocidad hacia el bloque (permite retroceder o esquivar de costado)
                        if ((now - guardState.LastGuardLogUtc).TotalSeconds > 1.0)
                        {
                            guardState.LastGuardLogUtc = now;
                            Dbg($"[BlockGuard] Freno en {mode} contra '{ng.DisplayName}' cell={cell} spd={spd:0.00}m/s");
                        }
                        double closing = Vector3D.Dot(desiredVel, moveDir);
                        return closing > 0.0 ? desiredVel - moveDir * closing : desiredVel;
                    }
                }
            }

            return desiredVel;
        }

        private bool TryPlanLocalPath3D(
            MyCubeGrid droneGrid,
            Vector3D worldGoal,
            string finalLabel,
            out List<MyWaypointInfo> waypoints,
            out string reason,
            int maxGoalRadius = 8)
        {
            waypoints = null;
            reason = "";

            var shape = GetOrBuildShipShape(droneGrid);
            var cams = GetConstructBlocks(droneGrid).OfType<Sandbox.ModAPI.IMyCameraBlock>().Where(c => c.IsWorking).ToList();

            Vector3D startCenter = droneGrid.PositionComp.WorldAABB.Center;
            Vector3D grav = MyGravityProviderSystem.CalculateNaturalGravityInPoint(startCenter);
            bool hasGrav = grav.LengthSquared() > 0.01;
            Vector3D planetUp = hasGrav ? -Vector3D.Normalize(grav) : droneGrid.WorldMatrix.Up;
            var planet = hasGrav ? MyGamePruningStructure.GetClosestPlanet(startCenter) : null;
            double maxSinTilt = ComputeWorkMaxSinTilt(droneGrid, grav, planetUp);

            bool insideCave = hasGrav && planet != null && IsVoxelHit(droneGrid, cams, startCenter, planetUp, 25.0);
            bool useOpenSkyGround = hasGrav && planet != null && !insideCave;
            bool checkVoxels = insideCave || !hasGrav;
            string envTag = !hasGrav ? "space" : (insideCave ? "cave" : "open");

            Vector3D horizRef = worldGoal - startCenter;
            horizRef -= planetUp * Vector3D.Dot(horizRef, planetUp);
            Vector3D axisZ = horizRef.LengthSquared() > 0.04 ? Vector3D.Normalize(horizRef) : Vector3D.Cross(planetUp, droneGrid.WorldMatrix.Right);
            if (axisZ.LengthSquared() < 0.01) axisZ = droneGrid.WorldMatrix.Forward;
            axisZ.Normalize();
            Vector3D axisY = planetUp;
            Vector3D axisX = Vector3D.Normalize(Vector3D.Cross(axisY, axisZ));

            double directDist = Vector3D.Distance(startCenter, worldGoal);
            double cellSize = directDist <= 28.0 ? 2.5 : (directDist <= 60.0 ? 3.5 : 5.0);
            double marginMeters = 12.0 + droneGrid.PositionComp.LocalAABB.HalfExtents.Length();

            Vector3D ToLocal(Vector3D w)
            {
                Vector3D d = w - startCenter;
                return new Vector3D(Vector3D.Dot(d, axisX), Vector3D.Dot(d, axisY), Vector3D.Dot(d, axisZ));
            }
            Vector3D ToWorld(Vector3D loc) => startCenter + axisX * loc.X + axisY * loc.Y + axisZ * loc.Z;

            Vector3D goalLocal = ToLocal(worldGoal);
            int minX = (int)Math.Floor((Math.Min(0.0, goalLocal.X) - marginMeters) / cellSize);
            int maxX = (int)Math.Ceiling((Math.Max(0.0, goalLocal.X) + marginMeters) / cellSize);
            int minY = (int)Math.Floor((Math.Min(0.0, goalLocal.Y) - marginMeters) / cellSize);
            int maxY = (int)Math.Ceiling((Math.Max(0.0, goalLocal.Y) + marginMeters) / cellSize);
            int minZ = (int)Math.Floor((Math.Min(0.0, goalLocal.Z) - marginMeters) / cellSize);
            int maxZ = (int)Math.Ceiling((Math.Max(0.0, goalLocal.Z) + marginMeters) / cellSize);

            int ClampSpan(ref int lo, ref int hi, int maxSpan)
            {
                if (hi - lo + 1 > maxSpan)
                {
                    int mid = (lo + hi) / 2;
                    lo = mid - maxSpan / 2;
                    hi = lo + maxSpan - 1;
                }
                return hi - lo + 1;
            }
            int nx = ClampSpan(ref minX, ref maxX, 28);
            int ny = ClampSpan(ref minY, ref maxY, 22);
            int nz = ClampSpan(ref minZ, ref maxZ, 28);

            Vector3I WorldToCell(Vector3D w)
            {
                Vector3D loc = ToLocal(w);
                return new Vector3I(
                    MathHelper.Clamp((int)Math.Round(loc.X / cellSize), minX, maxX),
                    MathHelper.Clamp((int)Math.Round(loc.Y / cellSize), minY, maxY),
                    MathHelper.Clamp((int)Math.Round(loc.Z / cellSize), minZ, maxZ));
            }
            Vector3D CellToWorld(Vector3I c) => ToWorld(new Vector3D(c.X * cellSize, c.Y * cellSize, c.Z * cellSize));

            Vector3D boxCenter = ToWorld(new Vector3D((minX + maxX) * 0.5 * cellSize, (minY + maxY) * 0.5 * cellSize, (minZ + maxZ) * 0.5 * cellSize));
            double boxRadius = Math.Sqrt(nx * nx + ny * ny + nz * nz) * cellSize * 0.6 + 8.0;
            var searchSphere = new BoundingSphereD(boxCenter, boxRadius);
            var nearbyEnts = new List<MyEntity>();
            MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref searchSphere, nearbyEnts);
            var nearbyGrids = nearbyEnts.OfType<MyCubeGrid>().Where(g => g != droneGrid && !g.IsPreview && g.Physics != null).ToList();

            // Si no hay estructuras cercanas ni cuevas, no hace falta A*
            if (nearbyGrids.Count == 0 && !checkVoxels)
            {
                reason = "open_no_obstacles";
                return false;
            }

            Vector3D startFwd = ClampWorkForward(droneGrid.WorldMatrix.Forward, hasGrav, planetUp, maxSinTilt, droneGrid.WorldMatrix.Forward);
            double hullMargin = 1.15;
            Vector3I startCell = WorldToCell(startCenter);
            Vector3I goalCell = WorldToCell(worldGoal);

            var blockedCache = new Dictionary<Vector3I, bool>();
            blockedCache[goalCell] = false;

            bool IsBlocked(Vector3I c)
            {
                if (c.X < minX || c.X > maxX || c.Y < minY || c.Y > maxY || c.Z < minZ || c.Z > maxZ)
                    return true;
                if (blockedCache.TryGetValue(c, out bool cached))
                    return cached;
                bool blocked = !IsShipShapeClear(droneGrid, shape, cams, CellToWorld(c), startFwd, planetUp, hullMargin,
                    nearbyGrids, planet, useOpenSkyGround, checkVoxels, droneGrid.WorldMatrix.Right);
                blockedCache[c] = blocked;
                return blocked;
            }

            // Si la celda destino exacta está ocupada por la estructura destino, aceptar cualquiera de sus vecinas libres más cercanas
            var goalSet = new HashSet<Vector3I>();
            if (IsShipShapeClear(droneGrid, shape, cams, CellToWorld(goalCell), startFwd, planetUp, hullMargin,
                    nearbyGrids, planet, useOpenSkyGround, checkVoxels, droneGrid.WorldMatrix.Right))
            {
                goalSet.Add(goalCell);
            }
            else
            {
                for (int r = 1; r <= maxGoalRadius && goalSet.Count == 0; r++)
                {
                    for (int dx = -r; dx <= r; dx++)
                    for (int dy = -r; dy <= r; dy++)
                    for (int dz = -r; dz <= r; dz++)
                    {
                        if (Math.Abs(dx) != r && Math.Abs(dy) != r && Math.Abs(dz) != r) continue;
                        var cand = new Vector3I(goalCell.X + dx, goalCell.Y + dy, goalCell.Z + dz);
                        if (cand.X < minX || cand.X > maxX || cand.Y < minY || cand.Y > maxY || cand.Z < minZ || cand.Z > maxZ) continue;
                        if (!IsBlocked(cand)) goalSet.Add(cand);
                    }
                }
            }
            if (goalSet.Count == 0)
            {
                reason = "no_clear_local_goal";
                return false;
            }

            var goalList = goalSet.ToList();
            double Heuristic(Vector3I c)
            {
                double bestH = double.MaxValue;
                for (int i = 0; i < goalList.Count; i++)
                {
                    var g = goalList[i];
                    double h = Math.Abs(c.X - g.X) + Math.Abs(c.Y - g.Y) + Math.Abs(c.Z - g.Z);
                    if (h < bestH) bestH = h;
                }
                return bestH;
            }

            // Si la nave arrancó rozando un bloque y los 6 vecinos inmediatos de startCell están bloqueados,
            // buscar la celda despejada más cercana (r=1..5) para salir primero a espacio libre y desde ahí correr A*.
            Vector3I[] escapeDirs = {
                Vector3I.Up, Vector3I.Right, Vector3I.Left,
                Vector3I.Forward, Vector3I.Backward, Vector3I.Down
            };
            Vector3I effectiveStart = startCell;
            var prePath = new List<Vector3I>();
            bool anyNeighborClear = false;
            for (int i = 0; i < escapeDirs.Length; i++)
            {
                if (!IsBlocked(startCell + escapeDirs[i])) { anyNeighborClear = true; break; }
            }
            if (!anyNeighborClear)
            {
                bool foundEscape = false;
                for (int r = 1; r <= 5 && !foundEscape; r++)
                {
                    for (int dx = -r; dx <= r && !foundEscape; dx++)
                    for (int dy = -r; dy <= r && !foundEscape; dy++)
                    for (int dz = -r; dz <= r && !foundEscape; dz++)
                    {
                        if (Math.Abs(dx) != r && Math.Abs(dy) != r && Math.Abs(dz) != r) continue;
                        var cand = new Vector3I(startCell.X + dx, startCell.Y + dy, startCell.Z + dz);
                        if (cand.X < minX || cand.X > maxX || cand.Y < minY || cand.Y > maxY || cand.Z < minZ || cand.Z > maxZ) continue;
                        if (!IsBlocked(cand))
                        {
                            effectiveStart = cand;
                            prePath.Add(cand);
                            foundEscape = true;
                        }
                    }
                }
            }
            blockedCache[startCell] = false;
            blockedCache[effectiveStart] = false;

            var open = new WorkMinHeap();
            var cameFrom = new Dictionary<Vector3I, Vector3I>();
            var gScore = new Dictionary<Vector3I, double> { [effectiveStart] = 0.0 };
            var closed = new HashSet<Vector3I>();
            open.Push(effectiveStart, Heuristic(effectiveStart));

            Vector3I[] neighbors = {
                Vector3I.Right, Vector3I.Left,
                Vector3I.Up, Vector3I.Down,
                Vector3I.Forward, Vector3I.Backward
            };

            Vector3I? reached = null;
            int iters = 0;
            while (open.Count > 0 && iters++ < 5000)
            {
                Vector3I cur = open.Pop();
                if (closed.Contains(cur)) continue;
                if (goalSet.Contains(cur)) { reached = cur; break; }
                closed.Add(cur);
                double curG = gScore[cur];
                for (int i = 0; i < neighbors.Length; i++)
                {
                    Vector3I nxt = cur + neighbors[i];
                    if (closed.Contains(nxt) || IsBlocked(nxt)) continue;
                    double proxPen = 0.0;
                    for (int pi = 0; pi < neighbors.Length; pi++)
                        if (IsBlocked(nxt + neighbors[pi])) proxPen += 1.5;
                    double tg = curG + 1.0 + proxPen;
                    if (!gScore.TryGetValue(nxt, out double oldG) || tg < oldG)
                    {
                        cameFrom[nxt] = cur;
                        gScore[nxt] = tg;
                        open.Push(nxt, tg + Heuristic(nxt));
                    }
                }
            }

            if (!reached.HasValue)
            {
                reason = $"astar_no_path(env={envTag})";
                return false;
            }

            var raw = new List<Vector3I> { reached.Value };
            var step = reached.Value;
            while (cameFrom.TryGetValue(step, out Vector3I prev)) { step = prev; raw.Add(step); }
            raw.Reverse();
            if (prePath.Count > 0 && raw[0] != effectiveStart)
                raw.Insert(0, effectiveStart);

            var simplified = new List<MyWaypointInfo>();
            for (int i = 1; i < raw.Count - 1; i++)
            {
                if (raw[i] - raw[i - 1] == raw[i + 1] - raw[i]) continue;
                simplified.Add(new MyWaypointInfo("NavPath", CellToWorld(raw[i])));
            }
            simplified.Add(new MyWaypointInfo(finalLabel, CellToWorld(reached.Value)));

            waypoints = simplified;
            reason = $"ok(env={envTag}, {raw.Count}->{simplified.Count} wps, grids={nearbyGrids.Count}, cell={cellSize:0.0}m)";
            return true;
        }

        private static VRage.Game.ModAPI.IMySlimBlock ResolveWorkSlimBlock(MyCubeGrid targetGrid, Vector3D blkPos)
        {
            if (targetGrid == null) return null;
            var rootSlim = targetGrid.GetCubeBlock(targetGrid.WorldToGridInteger(blkPos));
            if (rootSlim != null) return rootSlim;
            var grp = MyCubeGridGroups.Static?.Mechanical?.GetGroup(targetGrid);
            if (grp == null) return null;
            foreach (var node in grp.Nodes)
            {
                var g = node.NodeData;
                if (g == null || g == targetGrid || g.IsPreview) continue;
                var s = g.GetCubeBlock(g.WorldToGridInteger(blkPos));
                if (s != null) return s;
            }
            return null;
        }

        private int RegisterUnreachableSkip(Vector3I cell, DateTime nowUtc, bool isWeld)
        {
            var st = GetNavState(_currentFlightGridId);
            int fc = (st.UnreachableFailCount.TryGetValue(cell, out int prev) ? prev : 0) + 1;
            st.UnreachableFailCount[cell] = fc;
            int skipSec = 86400; // omitido hasta nueva orden o hasta que progrese otro bloque
            _skippedWorkBlocks[cell] = nowUtc.AddSeconds(skipSec);
            return skipSec;
        }

        private bool RouteToWorkBlock(
            MyCubeGrid droneGrid,
            MyCubeGrid targetGrid,
            Vector3D blkPos,
            Vector3D approachNormal,
            bool isWeld)
        {
            string modeTag = isWeld ? "WELD" : "GRIND";
            bool posShifted = _activeNativeFlight != null &&
                              _activeNativeFlight.WorkBlockPos.HasValue &&
                              Vector3D.DistanceSquared(_activeNativeFlight.WorkBlockPos.Value, blkPos) > 0.1;
            bool withinJitterCooldown = posShifted &&
                                        _activeNativeFlight.Mode == modeTag &&
                                        Vector3D.DistanceSquared(_activeNativeFlight.WorkBlockPos.Value, blkPos) <= 9.0 &&
                                        (DateTime.UtcNow - _activeNativeFlight.StartedUtc).TotalSeconds < 1.5;
            bool targetChanged = _activeNativeFlight == null ||
                                 _activeNativeFlight.Mode != modeTag ||
                                 !_activeNativeFlight.WorkBlockPos.HasValue ||
                                 (posShifted && !withinJitterCooldown);

            var activeCell = targetGrid.WorldToGridInteger(blkPos);
            if (!targetChanged)
            {
                var slimNow = ResolveWorkSlimBlock(targetGrid, blkPos);
                {
                    float curInt = slimNow != null ? slimNow.Integrity : -1f;
                    var nowUtc = DateTime.UtcNow;
                    if (!_progressCell.HasValue || _progressCell.Value != activeCell)
                    {
                        _progressCell = activeCell;
                        _progressIntegrity = curInt;
                        _progressSinceUtc = nowUtc;
                        _progressRetries = 0;
                        GetNavState(_currentFlightGridId).CloseRangeTimerReset = false;
                    }
                    else
                    {
                        bool progressed = slimNow != null && (isWeld ? (curInt > _progressIntegrity + 0.01f) : (curInt < _progressIntegrity - 0.01f));
                        if (progressed)
                        {
                            _progressIntegrity = curInt;
                            _progressSinceUtc = nowUtc;
                            _progressRetries = 0;
                            var progSt = GetNavState(_currentFlightGridId);
                            progSt.CloseRangeTimerReset = false;
                            progSt.UnreachableFailCount.Remove(activeCell);
                            if (progSt.SkippedWorkBlocks.Count > 0)
                            {
                                progSt.SkippedWorkBlocks.Clear();
                                progSt.UnreachableFailCount.Clear();
                            }
                        }
                        else
                        {
                            double distToBlk = Vector3D.Distance(droneGrid.PositionComp.WorldAABB.Center, blkPos);
                            double shipSpd = droneGrid.Physics != null ? droneGrid.Physics.LinearVelocity.Length() : 0.0;
                            double noProgSec = (nowUtc - _progressSinceUtc).TotalSeconds;
                            var navDbgState = GetNavState(_currentFlightGridId);
                            if ((nowUtc - navDbgState.LastWorkNavDbgUtc).TotalSeconds >= 2.5)
                            {
                                navDbgState.LastWorkNavDbgUtc = nowUtc;
                                string slimTag = slimNow == null ? " slim=null" : "";
                                Dbg($"[worknav-dbg] {modeTag} cell={activeCell} dist={distToBlk:0.0}m spd={shipSpd:0.00}m/s int={curInt:0.0} dt={noProgSec:0.0}s wp={_activeNativeFlight?.RouteIndex ?? -1}/{_activeNativeFlight?.RouteQueue?.Count ?? 0}{slimTag}");
                            }
                            bool inCloseRange = distToBlk <= 8.5 || (_activeNativeFlight != null && _activeNativeFlight.InWorkInsertPhase);
                            if (inCloseRange && !GetNavState(_currentFlightGridId).CloseRangeTimerReset)
                            {
                                GetNavState(_currentFlightGridId).CloseRangeTimerReset = true;
                                _progressSinceUtc = nowUtc;
                                noProgSec = 0.0;
                            }
                            bool isMoving = shipSpd >= 0.35;
                            double transitTimeoutSec = Math.Max(40.0, Math.Min(180.0, distToBlk / 1.5));
                            double shipAngSpd = droneGrid.Physics != null ? droneGrid.Physics.AngularVelocity.Length() : 0.0;
                            bool isRotatingToAlign = !isWeld && shipAngSpd >= 0.08 && noProgSec < 12.0;
                            bool stallClose = inCloseRange && !isMoving && !isRotatingToAlign && noProgSec > 6.0;
                            bool stallTransit = !inCloseRange && !isMoving && noProgSec > 10.0;
                            bool timedOut = noProgSec > transitTimeoutSec;
                            if (stallClose || stallTransit || timedOut)
                            {
                                string hardCellKey = $"{droneGrid.EntityId}:{targetGrid.EntityId}:{activeCell.X},{activeCell.Y},{activeCell.Z}:{(isWeld ? "W" : "G")}";
                                _hardCellRetries.TryGetValue(hardCellKey, out int hardRetries);
                                hardRetries++;
                                _hardCellRetries[hardCellKey] = hardRetries;
                                _progressRetries = Math.Max(_progressRetries + 1, hardRetries);
                                if (_progressRetries <= 2 && _activeNativeFlight?.WorkInsertDir != null)
                                {
                                    _avoidFaceNormal = -Vector3D.Normalize(_activeNativeFlight.WorkInsertDir.Value);
                                    _progressSinceUtc = nowUtc;
                                    if (isWeld)
                                {
                                    var wBlocks = GetConstructBlocks(droneGrid).OfType<Sandbox.ModAPI.IMyShipWelder>().ToList();
                                    int wFunc = wBlocks.Count(w => w.IsFunctional);
                                    int wOn = wBlocks.Count(w => w.IsFunctional && w.Enabled);
                                    var bw = wBlocks.Where(w => w.IsFunctional)
                                        .OrderBy(w => Vector3D.DistanceSquared(w.WorldMatrix.Translation, blkPos))
                                        .FirstOrDefault();
                                    double tipD = bw != null ? Vector3D.Distance(bw.WorldMatrix.Translation + bw.WorldMatrix.Forward * bw.PositionComp.LocalAABB.HalfExtents.Z, blkPos) : -1;
                                    double aimDot = (bw != null && tipD > 0.05) ? Vector3D.Dot(bw.WorldMatrix.Forward, Vector3D.Normalize(blkPos - bw.WorldMatrix.Translation)) : 0;
                                    var slimMiss = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                                    slimNow?.GetMissingComponents(slimMiss);
                                    var uStock = GetWelderUsableStock(droneGrid);
                                    string missDiag = string.Join(",", slimMiss.Select(kv => $"{kv.Key}:need={kv.Value}/usable={(uStock.TryGetValue(kv.Key, out double uv) ? uv : 0):0}"));
                                    string dmgFlag = wFunc < wBlocks.Count ? $" DAÑADOS({wBlocks.Count - wFunc})" : "";
                                    Dbg($"[weld-diag] int={curInt:0.0} welders={wFunc}/{wBlocks.Count}(on={wOn}){dmgFlag} tipDist={tipD:0.00}m aimDot={aimDot:0.00} [{missDiag}]");
                                }
                                Dbg($"[worknav] {modeTag} sin progreso tras {noProgSec:0.0}s (dist={distToBlk:0.0}m, spd={shipSpd:0.00}m/s, angSpd={shipAngSpd:0.00}, int={curInt:0.0}). Replanificando por otra cara.");
                                    StopNativeAi(droneGrid);
                                    targetChanged = true;
                                }
                                else
                                {
                                    int skipSec1 = RegisterUnreachableSkip(activeCell, nowUtc, isWeld);
                                    int fc1 = GetNavState(_currentFlightGridId).UnreachableFailCount[activeCell];
                                    _progressCell = null;
                                    _avoidFaceNormal = null;
                                    _progressRetries = 0;
                                    _hardCellRetries.Remove(hardCellKey);
                                    if (_mission != null)
                                    {
                                        if (isWeld) _mission.WeldSingleBlockPos = null;
                                        else _mission.GrindSingleBlockPos = null;
                                    }
                                    Dbg($"[worknav] {modeTag} sin progreso tras 2 intentos. Omitiendo bloque {skipSec1}s (fallo #{fc1}).");
                                    StopNativeAi(droneGrid);
                                    return false;
                                }
                            }
                        }
                    }
                }
                if (!targetChanged) return true;
            }
            else
            {
                _avoidFaceNormal = null;
                _progressCell = activeCell;
                var slimInit = ResolveWorkSlimBlock(targetGrid, blkPos);
                _progressIntegrity = slimInit != null ? slimInit.Integrity : 0f;
                _progressSinceUtc = DateTime.UtcNow;
                _progressRetries = 0;
                GetNavState(_currentFlightGridId).CloseRangeTimerReset = false;
            }

            var gridCell = targetGrid.WorldToGridInteger(blkPos);
            if (_skippedWorkBlocks.TryGetValue(gridCell, out var skipUntil) && DateTime.UtcNow < skipUntil)
                return false;

            if (TryPlanWorkPath3D(droneGrid, targetGrid, blkPos, approachNormal, isWeld, out var wps, out var goalCenter, out var insDir, out var planInfo))
            {
                var firstWp = wps[0];
                var restWps = wps.Count > 1 ? wps.Skip(1) : null;
                Dbg($"[worknav] {modeTag} fase1 staging: {planInfo}");
                if (SetNativeAiWaypoint(droneGrid, firstWp.Coords, firstWp.Name, 3.5f, true, true, 0f, out _, customWaypoints: restWps, flightModeTag: modeTag, targetGridId: targetGrid.EntityId))
                {
                    _activeNativeFlight.FinalTargetPos = goalCenter;
                    _activeNativeFlight.WorkBlockPos = blkPos;
                    _activeNativeFlight.WorkInsertDir = insDir;
                    _activeNativeFlight.WorkTargetGridId = targetGrid.EntityId;
                    _activeNativeFlight.IsWeldWork = isWeld;
                    return true;
                }
            }

            int skipSec2 = RegisterUnreachableSkip(gridCell, DateTime.UtcNow, isWeld);
            int fc2 = GetNavState(_currentFlightGridId).UnreachableFailCount[gridCell];
            if (_mission != null)
            {
                if (isWeld) _mission.WeldSingleBlockPos = null;
                else _mission.GrindSingleBlockPos = null;
            }
            Dbg($"[worknav] {modeTag} bloque omitido {skipSec2}s (fallo #{fc2}) ({planInfo}). Buscando otro bloque.");
            StopNativeAi(droneGrid);
            return false;
        }
    }
}