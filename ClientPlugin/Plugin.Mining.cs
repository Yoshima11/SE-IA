using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.GameSystems;
using Sandbox.ModAPI;
using VRage.Game.ModAPI;
using VRage.Voxels;
using VRageMath;

namespace ClientPlugin
{
    public partial class Plugin
    {
        private struct DrillProfile
        {
            public bool HasDrills;
            public Vector3D DrillCenterWorld;
            public Vector3D DrillForwardWorld;
            public Vector3D DrillOffsetLocal;
            public double RetreatThrustN;   // Empuje efectivo en -DrillForwardWorld (para salir en reversa)
            public double UpThrustN;        // Empuje efectivo contra la gravedad
            public double MaxSlopeRad;      // Ángulo máximo seguro subible cargada
            public bool UseVerticalShaft;   // true si los taladros apuntan hacia abajo y tiene sustentación suficiente
        }

        private struct OreVeinScanResult
        {
            public bool Found;
            public string VoxelName;
            public bool IsPlanet;
            public string OreName;
            public Vector3D Centroid;
            public Vector3D SurfacePoint;
            public double DepthMeters;
            public List<Vector3D> Points;
        }

        private static DrillProfile ComputeDrillProfile(MyCubeGrid grid)
        {
            var prof = new DrillProfile
            {
                HasDrills = false,
                DrillCenterWorld = grid.PositionComp.WorldAABB.Center,
                DrillForwardWorld = grid.WorldMatrix.Forward,
                DrillOffsetLocal = Vector3D.Zero,
                RetreatThrustN = 0.0,
                UpThrustN = 0.0,
                MaxSlopeRad = MathHelper.ToRadians(20.0),
                UseVerticalShaft = false
            };

            var blocks = GetConstructBlocks(grid).ToList();
            var drills = blocks.OfType<IMyShipDrill>().Where(d => d.IsFunctional).ToList();
            if (drills.Count == 0) return prof;

            Vector3D centerSum = Vector3D.Zero;
            Vector3D fwdSum = Vector3D.Zero;
            foreach (var d in drills)
            {
                centerSum += d.WorldMatrix.Translation + d.WorldMatrix.Forward * d.PositionComp.LocalAABB.HalfExtents.Z;
                fwdSum += d.WorldMatrix.Forward;
            }
            prof.HasDrills = true;
            prof.DrillCenterWorld = centerSum / drills.Count;
            prof.DrillForwardWorld = fwdSum.LengthSquared() > 1e-4 ? Vector3D.Normalize(fwdSum) : grid.WorldMatrix.Forward;

            Vector3D worldOffset = prof.DrillCenterWorld - grid.PositionComp.WorldAABB.Center;
            var wm = grid.WorldMatrix;
            prof.DrillOffsetLocal = new Vector3D(
                Vector3D.Dot(worldOffset, wm.Right),
                Vector3D.Dot(worldOffset, wm.Up),
                Vector3D.Dot(worldOffset, wm.Forward));

            var grav = MyGravityProviderSystem.CalculateNaturalGravityInPoint(grid.PositionComp.WorldAABB.Center);
            double gravMag = grav.Length();
            Vector3D upDir = gravMag > 0.05 ? -(Vector3D)grav / gravMag : grid.WorldMatrix.Up;
            Vector3D retreatDir = -prof.DrillForwardWorld;

            foreach (var t in blocks.OfType<IMyThrust>().Where(t => t.IsFunctional && t.Enabled))
            {
                Vector3D pushDir = t.WorldMatrix.Backward;
                double alignRetreat = Vector3D.Dot(pushDir, retreatDir);
                if (alignRetreat > 0.15)
                    prof.RetreatThrustN += t.MaxEffectiveThrust * alignRetreat;

                double alignUp = Vector3D.Dot(pushDir, upDir);
                if (alignUp > 0.15)
                    prof.UpThrustN += t.MaxEffectiveThrust * alignUp;
            }

            if (gravMag > 0.05)
            {
                double maxSafeMassKg = GetMaxSafeLoadableMassKg(grid);
                double massKg = (maxSafeMassKg < double.MaxValue && maxSafeMassKg > 0.0)
                    ? maxSafeMassKg
                    : (grid.Physics?.Mass ?? 10000.0);
                double sinMax = (0.75 * prof.RetreatThrustN) / Math.Max(1.0, massKg * gravMag);
                sinMax = MathHelper.Clamp(sinMax, 0.12, 1.0); // piso ~7° para evitar divisiones por 0
                prof.MaxSlopeRad = Math.Asin(sinMax);

                double downDot = Vector3D.Dot(prof.DrillForwardWorld, -upDir);
                prof.UseVerticalShaft = downDot > 0.75 && prof.UpThrustN > massKg * gravMag * 1.15;
            }
            else
            {
                // Espacio/asteroide: sin gravedad, puede atacar en cualquier ángulo.
                prof.MaxSlopeRad = Math.PI * 0.5;
                prof.UseVerticalShaft = false;
            }

            return prof;
        }

        private static string NormalizeOreName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = RemoveAccents(raw.Trim().ToLowerInvariant());
            if (s.Contains("hierro") || s == "iron" || s == "fe") return "Iron";
            if (s.Contains("niquel") || s == "nickel" || s == "ni") return "Nickel";
            if (s.Contains("silicio") || s == "silicon" || s == "si") return "Silicon";
            if (s.Contains("cobalto") || s == "cobalt" || s == "co") return "Cobalt";
            if (s.Contains("magnesio") || s == "magnesium" || s == "mg") return "Magnesium";
            if (s.Contains("plata") || s == "silver" || s == "ag") return "Silver";
            if (s.Contains("oro") || s == "gold" || s == "au") return "Gold";
            if (s.Contains("platino") || s == "platinum" || s == "pt") return "Platinum";
            if (s.Contains("uranio") || s == "uranium" || s == "u") return "Uranium";
            if (s.Contains("hielo") || s == "ice") return "Ice";
            if (s.Contains("piedra") || s == "stone") return "Stone";
            return raw.Trim();
        }

        private static OreVeinScanResult ScanOreVein3D(Vector3D centerPos, string oreFilterRaw, double radiusMeters = 45.0, double stepMeters = 3.0)
        {
            string oreFilter = NormalizeOreName(oreFilterRaw);
            var res = new OreVeinScanResult
            {
                Found = false,
                OreName = oreFilter,
                Centroid = centerPos,
                SurfacePoint = centerPos,
                DepthMeters = 0.0,
                Points = new List<Vector3D>()
            };

            try
            {
                var sphere = new BoundingSphereD(centerPos, radiusMeters);
                var voxels = new List<MyVoxelBase>();
                MyGamePruningStructure.GetAllVoxelMapsInSphere(ref sphere, voxels);
                if (voxels.Count == 0)
                {
                    Dbg($"[mine-scan] Sin vóxeles en radio {radiusMeters:0}m alrededor de {centerPos:0}");
                    return res;
                }

                // Priorizar planeta más cercano o asteroide que contenga el punto
                MyVoxelBase targetVoxel = voxels
                    .OrderBy(v => v is MyPlanet ? 0 : 1)
                    .ThenBy(v => Vector3D.DistanceSquared(v.PositionComp.WorldAABB.Center, centerPos))
                    .First();

                var storage = targetVoxel.Storage;
                if (storage == null) return res;

                res.VoxelName = targetVoxel.StorageName ?? targetVoxel.DisplayName ?? "voxel";
                res.IsPlanet = targetVoxel is MyPlanet;

                if (targetVoxel is MyPlanet planet)
                {
                    Vector3D tmp = centerPos;
                    res.SurfacePoint = planet.GetClosestSurfacePointGlobal(ref tmp);
                }

                int steps = Math.Max(1, (int)Math.Floor(radiusMeters / stepMeters));
                int maxSteps = Math.Min(steps, 16); // tope 33x33x33 max; muestreo rápido por cubo pequeño
                var data = new MyStorageData(MyStorageDataTypeFlags.ContentAndMaterial);
                data.Resize(Vector3I.One);
                Vector3D origin = targetVoxel.PositionLeftBottomCorner;

                var oreDefCache = new Dictionary<byte, string>();
                Vector3D sum = Vector3D.Zero;

                for (int ix = -maxSteps; ix <= maxSteps; ix++)
                {
                    for (int iy = -maxSteps; iy <= maxSteps; iy++)
                    {
                        for (int iz = -maxSteps; iz <= maxSteps; iz++)
                        {
                            Vector3D samplePos = centerPos + new Vector3D(ix * stepMeters, iy * stepMeters, iz * stepMeters);
                            if (Vector3D.DistanceSquared(samplePos, centerPos) > radiusMeters * radiusMeters)
                                continue;

                            Vector3I vc;
                            MyVoxelCoordSystems.WorldPositionToVoxelCoord(origin, ref samplePos, out vc);
                            storage.ReadRange(data, MyStorageDataTypeFlags.ContentAndMaterial, 0, vc, vc);
                            byte content = data.Content(0);
                            if (content < 64) continue;

                            byte matIdx = data.Material(0);
                            if (!oreDefCache.TryGetValue(matIdx, out string minedOre))
                            {
                                var matDef = MyDefinitionManager.Static?.GetVoxelMaterialDefinition(matIdx);
                                minedOre = matDef?.MinedOre ?? "";
                                oreDefCache[matIdx] = minedOre;
                            }

                            if (string.IsNullOrEmpty(minedOre)) continue;
                            if (!string.IsNullOrEmpty(oreFilter))
                            {
                                if (!minedOre.Equals(oreFilter, StringComparison.OrdinalIgnoreCase)) continue;
                            }
                            else
                            {
                                if (minedOre.Equals("Stone", StringComparison.OrdinalIgnoreCase)) continue;
                            }

                            res.Points.Add(samplePos);
                            sum += samplePos;
                        }
                    }
                }

                if (res.Points.Count > 0)
                {
                    res.Found = true;
                    res.Centroid = sum / res.Points.Count;
                    if (res.IsPlanet && targetVoxel is MyPlanet pl)
                    {
                        Vector3D c = res.Centroid;
                        res.SurfacePoint = pl.GetClosestSurfacePointGlobal(ref c);
                        res.DepthMeters = Vector3D.Distance(res.SurfacePoint, res.Centroid);
                    }
                    // Ordenar por cercanía al centroide / entrada para barrido ordenado
                    res.Points = res.Points.OrderBy(p => Vector3D.DistanceSquared(p, res.SurfacePoint)).ToList();
                }

                Dbg($"[mine-scan] voxel='{res.VoxelName}' planet={res.IsPlanet} ore='{(string.IsNullOrEmpty(oreFilter) ? "ANY" : oreFilter)}' pts={res.Points.Count} depth={res.DepthMeters:0.0}m");
            }
            catch (Exception ex)
            {
                Dbg($"[mine-scan] ERROR: {ex.Message}");
            }

            return res;
        }
    }
}