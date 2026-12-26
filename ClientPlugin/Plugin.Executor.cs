using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using Sandbox.ModAPI.Ingame;
using SpaceEngineers.Game.ModAPI.Ingame;
using VRage;
using VRage.Game.ModAPI.Ingame;

namespace ClientPlugin
{
    public partial class Plugin
    {
        private readonly List<string> _pendingLocalNotes = new();
        private string _lastOrderText = "";
        private string _lastShipSummary = "";

        private (string token, string resolvedName, long? entityId) ResolveTarget(string raw)
        {
            if (long.TryParse(raw, out long directId)) return (raw, raw, directId);
            if (string.IsNullOrWhiteSpace(raw))
                return (raw, raw, null);

            if (_blockCodeToId.TryGetValue(raw, out long idByCode))
            {
                _blockCodeMap.TryGetValue(raw, out var realName);
                return (raw, realName ?? raw, idByCode);
            }

            if (_blockCodeMap.TryGetValue(raw, out var mappedName))
            {
                _blockNameToId.TryGetValue(mappedName, out long idByName);
                return (raw, mappedName, idByName != 0 ? idByName : null);
            }

            if (_blockNameToId.TryGetValue(raw, out long idDirect))
                return (raw, raw, idDirect);

            return (raw, raw, null);
        }

        private List<string> ExecutePlan(string json, MyCubeGrid grid, out bool sentToPb)
        {
            sentToPb = false;
            var actions = ParseMultipleJsons(json);
            if (actions.Count == 0)
            {
                _ordersWithNoAction++;
                AbortMission();
                return new List<string> { "ERR|No pude interpretar esa orden" };
            }

            foreach (var a in actions)
            {
                if (GetAction(a) == "SAVE_SEQUENCE")
                {
                    string seqName = Extract(a, "name");
                    int stepsIdx = a.IndexOf("\"steps\"", StringComparison.Ordinal);
                    string stepsArr = "[]";
                    if (stepsIdx >= 0)
                    {
                        int openBr = a.IndexOf('[', stepsIdx);
                        int closeBr = a.LastIndexOf(']');
                        if (openBr >= 0 && closeBr > openBr)
                            stepsArr = a.Substring(openBr, closeBr - openBr + 1);
                    }
                    if (!string.IsNullOrEmpty(seqName) && seqName != "0" && stepsArr != "[]")
                    {
                        SaveLearnedSequence(seqName, stepsArr);
                        AbortMission();
                        return new List<string> { $"OK|Secuencia '{seqName}' guardada en memoria permanente" };
                    }
                }
            }

            bool hasWait = actions.Any(a => GetAction(a) == "WAIT");
            int repeatCount = 1;
            float intervalSec = 0f;
            foreach (var a in actions)
            {
                if (int.TryParse(Extract(a, "repeat"), out int r) && r > repeatCount)
                    repeatCount = Math.Min(r, 20);
                if (float.TryParse(Extract(a, "interval"), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float iv) && iv > intervalSec)
                    intervalSec = iv;
            }

            if (hasWait || repeatCount > 1)
            {
                var cleanSteps = actions
                    .Select(a => System.Text.RegularExpressions.Regex.Replace(a, ",?\\s*\"(repeat|interval)\"\\s*:\\s*[0-9.]+", ""))
                    .ToList();

                _activeSequences.Add(new DynamicSequence
                {
                    Name = _lastOrderText,
                    TargetGrid = grid.DisplayName,
                    StepJsons = cleanSteps,
                    CurrentIndex = 0,
                    NextStepReadyUtc = DateTime.UtcNow,
                    RemainingRepeats = repeatCount,
                    RepeatIntervalSeconds = intervalSec
                });

                AbortMission();
                ProcessActiveSequences();
                string repNote = repeatCount > 1 ? $" ({repeatCount} ciclos)" : "";
                return new List<string> { $"OK|Secuencia dinámica iniciada ({cleanSteps.Count} pasos{repNote})" };
            }

            return ExecuteSinglePlanStep(json, grid, out sentToPb);
        }



        private string StartAgentWeldStep(MyCubeGrid droneGrid, string targetQuery)
        {
            if (droneGrid == null) return "ERR|No se detectó la nave soldadora";

            bool hasWelders = GetConstructBlocks(droneGrid).OfType<IMyShipWelder>().Any(w => w.IsFunctional);
            if (!hasWelders)
                return "ERR|Esta nave no tiene soldadores (IMyShipWelder) operativos";

            string rawTarget = (targetQuery ?? "").Trim();

            if (!string.IsNullOrEmpty(rawTarget) && _weldTargetMap.TryGetValue(rawTarget, out var specificTarget))
            {
                var targetGrid = MyEntities.GetEntityById(specificTarget.GridId) as MyCubeGrid;
                if (targetGrid == null)
                    return $"ERR|La estructura del objetivo {rawTarget} ya no está disponible";

                if (_mission != null)
                {
                    _mission.WaitingForWeld = true;
                    _mission.WaitingForGrind = false;
                    _mission.WaitingForApproach = false;
                    _mission.WeldTargetGridId = targetGrid.EntityId;
                    _mission.WeldTargetGridName = targetGrid.DisplayName;
                    _mission.WeldTargetCode = specificTarget.Code;
                    _mission.WeldSingleBlockPos = specificTarget.GridPos;
                    _mission.NextWorkCheckUtc = DateTime.UtcNow;
                }
                _currentAutoMode = "WELD";
                ShowChat($"SeAI: Soldando {specificTarget.Code} ({specificTarget.BlockLabel}) en '{targetGrid.DisplayName}'...");
                return $"OK|Soldando {specificTarget.Code} en '{targetGrid.DisplayName}'";
            }

            string q = NormalizeForMatch(rawTarget);
            if (q == "0" || q == "auto") q = "";

            var myPos = droneGrid.WorldMatrix.Translation;
            MyCubeGrid bestGrid = null;
            double bestScore = double.MaxValue;

            foreach (var ent in MyEntities.GetEntities())
            {
                if (!(ent is MyCubeGrid otherGrid) || otherGrid == droneGrid) continue;
                if (MyCubeGridGroups.Static?.Mechanical?.GetGroup(droneGrid)?.Nodes.Any(n => n.NodeData == otherGrid) == true)
                    continue;

                double dist = VRageMath.Vector3D.Distance(myPos, otherGrid.WorldMatrix.Translation);
                if (dist > 1500.0) continue;

                bool hasWork = otherGrid.GetBlocks().Any(s => !s.IsFullIntegrity) ||
                               otherGrid.GetFatBlocks<MyCubeBlock>().OfType<Sandbox.ModAPI.IMyProjector>()
                                   .Any(p => p.IsWorking && p.ProjectedGrid != null);
                if (!hasWork) continue;

                string gNorm = NormalizeForMatch(otherGrid.DisplayName);
                if (!string.IsNullOrEmpty(q) && !gNorm.Contains(q)) continue;

                if (dist < bestScore) { bestScore = dist; bestGrid = otherGrid; }
            }

            if (bestGrid == null)
                return $"ERR|No encontré ningún objetivo soldable{(string.IsNullOrEmpty(rawTarget) ? "" : $" '{rawTarget}'")}";

            if (_mission != null)
            {
                _mission.WaitingForWeld = true;
                _mission.WaitingForGrind = false;
                _mission.WaitingForApproach = false;
                _mission.WeldTargetGridId = bestGrid.EntityId;
                _mission.WeldTargetGridName = bestGrid.DisplayName;
                _mission.WeldTargetCode = "";
                _mission.WeldSingleBlockPos = null;
                _mission.NextWorkCheckUtc = DateTime.UtcNow;
            }
            _currentAutoMode = "WELD";
            ShowChat($"SeAI: Iniciando soldadura sobre '{bestGrid.DisplayName}'...");
            return $"OK|Soldando '{bestGrid.DisplayName}'";
        }

        private string StartAgentGrindStep(MyCubeGrid droneGrid, string targetQuery)
        {
            if (droneGrid == null) return "ERR|No se detectó la nave";

            bool hasGrinders = GetConstructBlocks(droneGrid)
                .OfType<IMyShipGrinder>().Any(g => g.IsFunctional);
            if (!hasGrinders)
                return "ERR|Esta nave no tiene amoladoras (IMyShipGrinder) operativas";

            string q = NormalizeForMatch(targetQuery ?? "");
            if (q == "0" || q == "auto") q = "";

            var myPos = droneGrid.WorldMatrix.Translation;
            MyCubeGrid bestGrid = null;
            double bestScore = double.MaxValue;

            foreach (var ent in MyEntities.GetEntities())
            {
                if (!(ent is MyCubeGrid otherGrid) || otherGrid == droneGrid) continue;
                if (MyCubeGridGroups.Static?.Mechanical?.GetGroup(droneGrid)?.Nodes
                    .Any(n => n.NodeData == otherGrid) == true)
                    continue;

                double dist = VRageMath.Vector3D.Distance(myPos, otherGrid.WorldMatrix.Translation);
                if (dist > 1500.0) continue;

                bool hasBlocks = otherGrid.GetBlocks().Any(s => !s.IsDestroyed);
                if (!hasBlocks) continue;

                string gNorm = NormalizeForMatch(otherGrid.DisplayName);
                if (!string.IsNullOrEmpty(q) && !gNorm.Contains(q)) continue;

                if (dist < bestScore) { bestScore = dist; bestGrid = otherGrid; }
            }

            if (bestGrid == null)
                return $"ERR|No encontré ningún objetivo para moler{(string.IsNullOrEmpty(targetQuery) ? "" : $" '{targetQuery}'")}";

            if (_mission != null)
            {
                _mission.WaitingForGrind = true;
                _mission.WaitingForWeld = false;
                _mission.WaitingForApproach = false;
                _mission.GrindTargetGridId = bestGrid.EntityId;
                _mission.GrindTargetGridName = bestGrid.DisplayName;
                _mission.GrindTargetCode = "";
                _mission.GrindSingleBlockPos = null;
                _mission.NextWorkCheckUtc = DateTime.UtcNow;
            }
            _currentAutoMode = "GRIND";
            ShowChat($"SeAI: Iniciando molienda sobre '{bestGrid.DisplayName}'...");
            return $"OK|Moliendo '{bestGrid.DisplayName}'";
        }

        private sealed class DynamicSequence
        {
            public string Name;
            public string TargetGrid;
            public List<string> StepJsons = new();
            public int CurrentIndex = 0;
            public DateTime NextStepReadyUtc = DateTime.MinValue;
            public int RemainingRepeats = 1;
            public float RepeatIntervalSeconds = 0f;
        }

        private readonly List<DynamicSequence> _activeSequences = new();
        private static readonly string LearnedSequencesPath =
            System.IO.Path.Combine(PluginDir, "learned_sequences.json");

        private static Dictionary<string, string> _learnedSequences;

        private static Dictionary<string, string> GetLearnedSequences()
        {
            if (_learnedSequences != null) return _learnedSequences;
            _learnedSequences = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (System.IO.File.Exists(LearnedSequencesPath))
                {
                    foreach (var line in System.IO.File.ReadAllLines(LearnedSequencesPath))
                    {
                        var sep = line.IndexOf('=');
                        if (sep > 0)
                            _learnedSequences[line.Substring(0, sep).Trim()] = line.Substring(sep + 1).Trim();
                    }
                }
            }
            catch { }
            return _learnedSequences;
        }

        private static void SaveLearnedSequence(string triggerPhrase, string stepsArrayJson)
        {
            string key = NormalizeForMatch(triggerPhrase);
            if (key.Length < 3 || string.IsNullOrWhiteSpace(stepsArrayJson)) return;

            var seqs = GetLearnedSequences();
            seqs[key] = stepsArrayJson.Trim();
            try
            {
                System.IO.File.WriteAllLines(LearnedSequencesPath, seqs.Select(kv => $"{kv.Key}={kv.Value}"));
                Dbg($"[learn] Secuencia guardada: '{key}' -> {stepsArrayJson.Trim()}");
            }
            catch { }
        }

        private bool TryStartLearnedSequence(string order, MyCubeGrid grid, out string feedbackMsg)
        {
            feedbackMsg = null;
            string q = NormalizeForMatch(order);
            if (q.Contains("guarda") || q.Contains("recuerda") || q.Contains("borra") || q.Contains("elimina"))
                return false;

            var seqs = GetLearnedSequences();
            foreach (var kv in seqs)
            {
                if (q == kv.Key || q.Contains(kv.Key))
                {
                    var steps = ParseMultipleJsons(kv.Value);
                    if (steps.Count == 0) continue;

                    _activeSequences.Add(new DynamicSequence
                    {
                        Name = kv.Key,
                        TargetGrid = grid.DisplayName,
                        StepJsons = steps,
                        CurrentIndex = 0,
                        NextStepReadyUtc = DateTime.UtcNow
                    });
                    feedbackMsg = $"Ejecutando secuencia '{kv.Key}' ({steps.Count} pasos).";
                    return true;
                }
            }
            return false;
        }

        private void ProcessActiveSequences()
        {
            if (_activeSequences.Count == 0) return;

            var now = DateTime.UtcNow;
            for (int i = _activeSequences.Count - 1; i >= 0; i--)
            {
                var seq = _activeSequences[i];
                if (now < seq.NextStepReadyUtc) continue;

                var (_, grid) = FindTarget(seq.TargetGrid, silent: true);
                if (grid == null)
                {
                    _activeSequences.RemoveAt(i);
                    continue;
                }

                if (seq.CurrentIndex >= seq.StepJsons.Count)
                {
                    seq.RemainingRepeats--;
                    if (seq.RemainingRepeats > 0)
                    {
                        seq.CurrentIndex = 0;
                        seq.NextStepReadyUtc = now.AddSeconds(Math.Max(seq.RepeatIntervalSeconds, 0.5f));
                        continue;
                    }
                    Dbg($"[sequence] Secuencia '{seq.Name}' completada");
                    _activeSequences.RemoveAt(i);
                    continue;
                }

                string stepJson = seq.StepJsons[seq.CurrentIndex];
                seq.CurrentIndex++;

                if (GetAction(stepJson) == "WAIT")
                {
                    float.TryParse(Extract(stepJson, "seconds"), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float sec);
                    seq.NextStepReadyUtc = now.AddSeconds(Math.Min(Math.Max(sec, 0.2f), 60f));
                    continue;
                }

                var res = ExecuteSinglePlanStep(stepJson, grid, out bool sentToPb);
                if (!sentToPb && res.Count > 0)
                    FormatAndShowResponse(res);

                seq.NextStepReadyUtc = now.AddSeconds(0.15f);
            }
        }

        private string DepositAllPlayerItems(MyCubeGrid grid, string dstBlockName)
        {
            try
            {
                var character = MySession.Static?.LocalHumanPlayer?.Character;
                if (character == null) return "ERR|Personaje no disponible";

                var playerInv = character.GetInventory() as IMyInventory;
                if (playerInv == null || playerInv.ItemCount == 0)
                    return "OK|Tu inventario ya estaba vacío";

                var targets = new List<(IMyInventory inv, MyCubeBlock block)>();
                if (!dstBlockName.Equals("auto", StringComparison.OrdinalIgnoreCase))
                {
                    var specific = FindBlockByCodeOrName(grid, dstBlockName);
                    if (specific != null && specific.HasInventory)
                    {
                        var inv = specific.GetInventory(0) as IMyInventory;
                        if (inv != null) targets.Add((inv, specific));
                    }
                }

                var playerPos = character.WorldMatrix.Translation;
                var nearbyCargos = GetConstructBlocks(grid)
                    .Where(b => b is IMyCargoContainer && b.HasInventory)
                    .OrderBy(b => VRageMath.Vector3D.DistanceSquared(playerPos, b.WorldMatrix.Translation));

                foreach (var b in nearbyCargos)
                {
                    var inv = b.GetInventory(0) as IMyInventory;
                    if (inv != null && !targets.Any(t => t.inv == inv))
                        targets.Add((inv, b));
                }

                if (targets.Count == 0)
                    return "ERR|No hay contenedores de carga disponibles en la nave";

                int eligibleStacks = 0;
                int movedStacks = 0;
                bool anySpaceAvailable = targets.Any(t => !t.inv.IsFull);

                for (int i = playerInv.ItemCount - 1; i >= 0; i--)
                {
                    var item = playerInv.GetItemAt(i);
                    if (item == null) continue;
                    string typeId = item.Value.Type.TypeId.ToString();
                    string sub = item.Value.Type.SubtypeId.ToString();

                    if (typeId.Contains("PhysicalGunObject") || sub.Contains("Bottle") || sub.Contains("Datapad"))
                        continue;

                    eligibleStacks++;
                    foreach (var (dstInv, _) in targets)
                    {
                        if (dstInv.IsFull) continue;
                        if (playerInv.TransferItemTo(dstInv, i, null, true, item.Value.Amount))
                        {
                            movedStacks++;
                            break;
                        }
                    }
                }

                if (eligibleStacks == 0)
                    return "OK|No tenías materiales sueltos para guardar (herramientas, armas y botellas conservadas)";

                _inventoryCache.Remove(grid.EntityId);

                if (movedStacks > 0)
                    return $"OK|Guardados {movedStacks}/{eligibleStacks} lotes de materiales en los contenedores de la nave";

                if (!anySpaceAvailable)
                    return "ERR|Todos los contenedores de la nave están llenos";

                _inventoryCache.Remove(grid.EntityId);

                double minDist = targets.Min(t => VRageMath.Vector3D.Distance(playerPos, t.block.WorldMatrix.Translation));
                return $"ERR|No se pudo transferir desde el traje (distancia al contenedor más cercano: {minDist:0} m; acércate a <10 m de un puerto/terminal o siéntate en una cabina)";
            }
            catch (Exception ex) { return $"ERR|Error al depositar: {ex.Message}"; }
        }

        private string GiveItemsToPlayer(MyCubeGrid grid, string itemSub, float amount)
        {
            try
            {
                var character = MySession.Static?.LocalHumanPlayer?.Character;
                if (character == null) return "ERR|Personaje no disponible";

                var playerInv = character.GetInventory() as IMyInventory;
                if (playerInv == null) return "ERR|Inventario del personaje no disponible";

                MyFixedPoint remaining = (MyFixedPoint)amount;
                MyFixedPoint movedTotal = 0;

                foreach (var b in GetConstructBlocks(grid))
                {
                    if (remaining <= 0) break;
                    if (!b.HasInventory) continue;

                    for (int invIdx = 0; invIdx < b.InventoryCount && remaining > 0; invIdx++)
                    {
                        var srcInv = b.GetInventory(invIdx) as IMyInventory;
                        if (srcInv == null) continue;

                        for (int i = srcInv.ItemCount - 1; i >= 0 && remaining > 0; i--)
                        {
                            var it = srcInv.GetItemAt(i);
                            if (it == null) continue;
                            string sub = it.Value.Type.SubtypeId.ToString();
                            if (!sub.Equals(itemSub, StringComparison.OrdinalIgnoreCase) &&
                                sub.IndexOf(itemSub, StringComparison.OrdinalIgnoreCase) < 0) continue;

                            MyFixedPoint toMove = it.Value.Amount < remaining ? it.Value.Amount : remaining;
                            if (srcInv.TransferItemTo(playerInv, i, null, true, toMove))
                            {
                                movedTotal += toMove;
                                remaining -= toMove;
                            }
                        }
                    }
                }
                _inventoryCache.Remove(grid.EntityId);
                return movedTotal > 0
                    ? $"OK|Transferidos {(double)movedTotal:0.##}x {itemSub} a tu inventario"
                    : $"ERR|No encontré '{itemSub}' en los contenedores de la nave";
            }
            catch (Exception ex) { return $"ERR|Error al extraer ítems: {ex.Message}"; }
        }

        private static void ApplyPowerProfile(MyCubeGrid grid, string mode, List<string> commands, List<string> localFeedback)
        {
            int count = 0;
            foreach (var b in GetConstructBlocks(grid))
            {
                var tb = b as IMyTerminalBlock;
                if (tb == null || string.IsNullOrEmpty(tb.CustomName) || IsProtectedPb(b)) continue;

                if (mode == "combat" || mode == "combate")
                {
                    if (b is IMyUserControllableGun || b is IMyReactor)
                    {
                        commands.Add($"INVOKE|{tb.CustomName}|TurnOn");
                        count++;
                    }
                    else if (b is IMyBatteryBlock)
                    {
                        commands.Add($"SET_PROP|{tb.CustomName}|ChargeMode|enum|Auto");
                        count++;
                    }
                    else if (b is IMyRefinery || b is IMyAssembler)
                    {
                        commands.Add($"INVOKE|{tb.CustomName}|TurnOff");
                        count++;
                    }
                }
                else if (mode == "save" || mode == "ahorro" || mode == "eco")
                {
                    if (b is IMyRefinery || b is IMyAssembler || b is IMyShipWelder || b is IMyShipGrinder || b is IMyShipDrill)
                    {
                        commands.Add($"INVOKE|{tb.CustomName}|TurnOff");
                        count++;
                    }
                    else if (b is IMyBatteryBlock)
                    {
                        commands.Add($"SET_PROP|{tb.CustomName}|ChargeMode|enum|Auto");
                        count++;
                    }
                }
                else
                {
                    if (b is IMyRefinery || b is IMyAssembler || b is IMyReactor || b is IMyGasGenerator)
                    {
                        commands.Add($"INVOKE|{tb.CustomName}|TurnOn");
                        count++;
                    }
                }
            }

            if (count == 0)
                localFeedback.Add("ERR|No encontré sistemas modificables para ese perfil");
            else
                localFeedback.Add($"OK|Perfil '{mode}' aplicado sobre {count} sistemas");
        }

        private static string BuildFullShipReport(MyCubeGrid grid)
        {
            float batCur = 0f, batMax = 0f, powOut = 0f, powMax = 0f;
            double h2Cur = 0, h2Cap = 0, o2Cur = 0, o2Cap = 0;
            int damaged = 0, totalVents = 0, pressurizedVents = 0;

            foreach (var b in GetConstructBlocks(grid))
            {
                if (b.SlimBlock != null && !b.SlimBlock.IsFullIntegrity) damaged++;

                if (b is IMyBatteryBlock bat)
                {
                    batCur += bat.CurrentStoredPower;
                    batMax += bat.MaxStoredPower;
                    powOut += bat.CurrentOutput;
                    powMax += bat.MaxOutput;
                }
                else if (b is IMyPowerProducer prod)
                {
                    powOut += prod.CurrentOutput;
                    powMax += prod.MaxOutput;
                }
                else if (b is IMyGasTank tank)
                {
                    string sub = "";
                    try { sub = b.BlockDefinition.Id.SubtypeName ?? ""; } catch { }
                    if (sub.IndexOf("Hydrogen", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        h2Cap += tank.Capacity;
                        h2Cur += tank.Capacity * tank.FilledRatio;
                    }
                    else
                    {
                        o2Cap += tank.Capacity;
                        o2Cur += tank.Capacity * tank.FilledRatio;
                    }
                }
                else if (b is IMyAirVent vent)
                {
                    totalVents++;
                    if (vent.CanPressurize && vent.GetOxygenLevel() > 0.5f) pressurizedVents++;
                }
            }

            var parts = new List<string>();
            if (batMax > 0f) parts.Add($"Baterías: {(batCur / batMax * 100f):0}% ({batCur:0.0}/{batMax:0.0} MWh)");
            if (powMax > 0f) parts.Add($"Potencia: {powOut:0.00}/{powMax:0.00} MW");
            if (h2Cap > 0) parts.Add($"H2: {(h2Cur / h2Cap * 100.0):0}%");
            if (o2Cap > 0) parts.Add($"O2: {(o2Cur / o2Cap * 100.0):0}%");
            if (totalVents > 0) parts.Add($"Presurización: {pressurizedVents}/{totalVents} zonas OK");
            parts.Add(damaged == 0 ? "Sin daños estructurales" : $"{damaged} bloques dañados");

            return string.Join(" | ", parts);
        }

        private static string BuildDamageReport(MyCubeGrid grid)
        {
            var damagedList = new List<string>();
            foreach (var b in GetConstructBlocks(grid))
            {
                if (b.SlimBlock != null && !b.SlimBlock.IsFullIntegrity)
                {
                    var tb = b as IMyTerminalBlock;
                    string name = !string.IsNullOrEmpty(tb?.CustomName) ? tb.CustomName : b.BlockDefinition.Id.SubtypeName;
                    float hp = (b.SlimBlock.Integrity / b.SlimBlock.MaxIntegrity) * 100f;
                    float missing = 100f - hp;
                    string tag = b.IsFunctional ? $"daño {missing:0}%" : $"INOPERATIVO, {hp:0}% construido";
                    damagedList.Add($"{name} ({tag})");
                }
            }
            if (damagedList.Count == 0)
                return "Todos los bloques funcionales están al 100% de integridad";

            var shown = damagedList.Take(8);
            string extra = damagedList.Count > 8 ? $" y {damagedList.Count - 8} más" : "";
            return $"Bloques con daños o incompletos ({damagedList.Count}): {string.Join(", ", shown)}{extra}";
        }

        private static string InferPropertyType(string prop, string value)
        {
            if (prop == "Color") return "color";
            if (prop == "Name") return "string";
            if (prop == "ChargeMode") return "enum";
            if (prop == "ShowOnHUD" || prop == "ShowInTerminal" || prop == "ShowInInventory" ||
                prop == "ShowInToolbarConfig" || prop == "OnOff" || prop == "RotorLock" ||
                prop == "Stockpile" || prop == "AutoLock" || prop == "Depressurize" ||
                prop == "GyroOverride" || prop == "RepeatMode")
                return "bool";
            if (value.Equals("true", StringComparison.OrdinalIgnoreCase) || value.Equals("false", StringComparison.OrdinalIgnoreCase))
                return "bool";
            return "float";
        }

        private void OnNativeFlightCompleted(MyCubeGrid grid, string completionMsg)
        {
            Dbg("[NativeAI] Completado: " + completionMsg);
            _currentAutoMode = "NONE";

            if (_mission != null)
            {
                _mission.WaitingForPb = false;

                // Ejecutar siguientes pasos encadenados en la cola FIFO
                while (_mission != null && _mission.PendingStepJsons.Count > 0 && !_mission.WaitingForPb && !_mission.WaitingForWeld && !_mission.WaitingForGrind)
                {
                    string nextStepJson = _mission.PendingStepJsons.Dequeue();
                    Dbg($"[chain] Siguiente paso tras vuelo ({_mission.PendingStepJsons.Count} restantes): {nextStepJson}");
                    var chainRes = ExecuteSinglePlanStep($"[{nextStepJson}]", grid, out bool chainSent);
                    if (!chainSent && chainRes.Count > 0)
                        FormatAndShowResponse(chainRes);
                    if (chainSent || _activeNativeFlight != null || _mission == null || _mission.WaitingForWeld || _mission.WaitingForGrind)
                        return;
                }

                AbortMission();
            }

            ShowChat($"Afirmativo, capitán. {completionMsg}");
        }

        private List<string> ExecuteSinglePlanStep(string json, MyCubeGrid grid, out bool sentToPb)
        {
            sentToPb = false;
            var localFeedback = new List<string>();
            var commands = new List<string>();
            var actions = ParseMultipleJsons(json);
            bool listedBlocks = false;
            bool invokedGroup = false;
            bool continueAgentLocally = false;
            bool queuedBlockingMotion = false;
            string agentObservation = "";

            if (actions.Count == 0)
            {
                _ordersWithNoAction++;
                AbortMission();
                localFeedback.Add("ERR|No pude interpretar esa orden");
                return localFeedback;
            }

            void AddUniqueCommand(string cmd)
            {
                if (!string.IsNullOrEmpty(cmd) && !commands.Contains(cmd))
                    commands.Add(cmd);
            }

            List<(string raw, string resolvedName, long? entityId)> GetTargetBlocks(string objJson)
            {
                var list = ExtractStringArray(objJson, "blocks");
                if (list.Count == 0)
                {
                    var single = Extract(objJson, "block");
                    if (!string.IsNullOrEmpty(single) && single != "0")
                        list.Add(single);
                }

                var resolved = new List<(string raw, string resolvedName, long? entityId)>();
                foreach (var item in list)
                    resolved.Add(ResolveTarget(item));
                return resolved;
            }

            void HandleBlockCommand((string raw, string resolvedName, long? entityId) target, string method)
            {
                var matchedGroup = GetGridGroups(grid).FirstOrDefault(
                    g => g != null && g.Name.Equals(target.resolvedName, StringComparison.OrdinalIgnoreCase));

                if (matchedGroup != null)
                {
                    invokedGroup = true;
                    var groupBlocks = new List<IMyTerminalBlock>();
                    matchedGroup.GetBlocks(groupBlocks);
                    bool anySupports = MethodCatalog.TryGetValue(method, out var reqIface)
                        && groupBlocks.OfType<MyCubeBlock>().Any(cb => BlockImplementsInterface(cb, reqIface));

                    if (!anySupports) return;
                    AddUniqueCommand($"INVOKE|{target.resolvedName}|{method}");
                    return;
                }

                if (invokedGroup) return;

                var (foundBlock, foundGroup, suggestions) = FindBestTargetCandidates(grid, target.raw, method);
                if (!string.IsNullOrEmpty(foundGroup))
                {
                    AddUniqueCommand($"INVOKE|{foundGroup}|{method}");
                    return;
                }

                if (foundBlock == null)
                {
                    if (suggestions.Count > 0)
                    {
                        var opts = string.Join(", ", suggestions.Select((s, i) => $"{i + 1}) {s.name} [{s.code}]"));
                        localFeedback.Add($"SAY|No encontré exactamente '{target.resolvedName}', capitán. Los compatibles más parecidos son: {opts}. ¿Cuál desea accionar?");
                    }
                    else
                    {
                        localFeedback.Add($"ERR|No encontré ningún bloque compatible con '{method}' parecido a '{target.resolvedName}'");
                    }
                    return;
                }

                long finalId = target.entityId ?? foundBlock.EntityId;
                var tb = foundBlock as IMyTerminalBlock;
                string finalName = !string.IsNullOrEmpty(tb?.CustomName) ? tb.CustomName : target.resolvedName;

                if (!ValidateInvoke(grid, finalName, method, out var err))
                {
                    localFeedback.Add($"ERR|{err}");
                    return;
                }

                AddUniqueCommand($"INVOKE_ID|{finalId}|{method}");
            }

            foreach (var a in actions)
            {
                var act = GetAction(a);
                if (act == null) continue;

                if (queuedBlockingMotion)
                {
                    _mission?.PendingStepJsons.Enqueue(a);
                    continue;
                }

                switch (act)
                {
                    case "NONE":
                        AbortMission();
                        localFeedback.Add("NONE|Sistemas en línea, capitán. ¿En qué puedo ayudarle?");
                        break;

                    case "DONE":
                    case "SAY":
                    case "ANSWER":
                    {
                        var text = Extract(a, "text");
                        if (string.IsNullOrEmpty(text) || text == "0") text = "Misión completada, capitán.";
                        AbortMission();
                        localFeedback.Add("SAY|" + text);
                        break;
                    }

                    case "CHAT":
                    {
                        AbortMission();
                        string orderSnapshot = _lastOrderText;
                        string shipSnapshot = BuildTacticalTelemetry(grid);
                        Task.Run(() =>
                        {
                            string reply = ChatWithAi(orderSnapshot, shipSnapshot);
                            _outputQueue.Enqueue((reply, null));
                        });
                        break;
                    }

                    case "BLOCK":
                    case "DO":
                    case "INVOKE":
                    case "SET":
                    case "SET_PROPERTY":
                    {
                        var method = Extract(a, "cmd");
                        if (string.IsNullOrEmpty(method) || method == "0")
                            method = Extract(a, "method");

                        var rawProp = Extract(a, "prop");
                        if (string.IsNullOrEmpty(rawProp) || rawProp == "0")
                            rawProp = Extract(a, "property");

                        var value = Extract(a, "val");
                        if (string.IsNullOrEmpty(value))
                            value = Extract(a, "value");

                        if (!string.IsNullOrEmpty(method) && method != "0")
                        {
                            foreach (var target in GetTargetBlocks(a))
                                HandleBlockCommand(target, method);
                        }
                        else if (!string.IsNullOrEmpty(rawProp) && rawProp != "0")
                        {
                            var prop = NormalizePropertyName(rawProp);
                            var type = Extract(a, "type");
                            if (string.IsNullOrEmpty(type) || type == "0")
                                type = InferPropertyType(prop, value);

                            if (type == "bool")
                                value = (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase)) ? "true" : "false";
                            else if (type == "color" || prop == "Color")
                                value = NormalizeColorValue(value);
                            else if (type == "float")
                                value = ClampPropertyValue(prop, value);

                            foreach (var target in GetTargetBlocks(a))
                            {
                                if (target.entityId.HasValue)
                                    AddUniqueCommand($"SET_PROP_ID|{target.entityId.Value}|{prop}|{type}|{value}");
                                else
                                    AddUniqueCommand($"SET_PROP|{target.resolvedName}|{prop}|{type}|{value}");
                            }
                        }
                        break;
                    }

                    case "NAVIGATE":
                    case "NAVIGATE_SIGNAL":
                    {
                        queuedBlockingMotion = true;
                        var destName = Extract(a, "name");
                        if (string.IsNullOrEmpty(destName) || destName == "0") destName = "Destino";
                        var xStr = Extract(a, "x");
                        var yStr = Extract(a, "y");
                        var zStr = Extract(a, "z");

                        string targetType = Extract(a, "targetType");
                        if (string.IsNullOrEmpty(targetType) || targetType == "0") targetType = null;

                        var matchedWp = FindBestNavigationWaypoint(grid, destName, targetType);
                        if (!string.IsNullOrEmpty(_lastOrderText))
                        {
                            var orderWp = FindBestNavigationWaypoint(grid, _lastOrderText, "Grid");
                            if (orderWp != null)
                                matchedWp = orderWp;
                        }

                        if (matchedWp != null)
                        {
                            destName = matchedWp.Name;
                            xStr = matchedWp.Coords.X.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                            yStr = matchedWp.Coords.Y.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                            zStr = matchedWp.Coords.Z.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                        }
                        else if (act == "NAVIGATE_SIGNAL")
                        {
                            AbortChainWithExplanation($"Navegación a señal '{destName}'",
                                $"No encontré ninguna señal llamada '{destName}'.");
                            return localFeedback;
                        }

                        var speedStr = Extract(a, "speed");
                        if (string.IsNullOrEmpty(speedStr) || speedStr == "0") speedStr = "100";

                        var distStr = Extract(a, "distance");
                        double standoff = 0.0;
                        bool hasCustomDist = double.TryParse(distStr, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out double parsedDist) && parsedDist > 0;

                        if (hasCustomDist)
                            standoff = parsedDist > 300.0 ? 150.0 : parsedDist;
                        else if (!RemoveAccents((_lastOrderText ?? "").ToLowerInvariant()).Contains("gps"))
                            standoff = 150.0;

                        if (double.TryParse(xStr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double tx) &&
                            double.TryParse(yStr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double ty) &&
                            double.TryParse(zStr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double tz))
                        {
                            var targetPos = new VRageMath.Vector3D(tx, ty, tz);
                            if (standoff > 0.0 && grid != null)
                            {
                                var origin = grid.WorldMatrix.Translation;
                                var dir = targetPos - origin;
                                double totalDist = dir.Length();
                                if (totalDist > standoff)
                                    targetPos = targetPos - (dir / totalDist) * standoff;
                            }

                            var altStr = Extract(a, "altitude");
                            bool hasCustomAlt = float.TryParse(altStr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float al) && al > 0;
                            float alt = hasCustomAlt ? al : 60f;
                            float spd = float.TryParse(speedStr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float sp) ? sp : 100f;

                            var navGrav = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(targetPos);
                            if (navGrav.LengthSquared() > 0.01)
                            {
                                double finalHoverAlt = hasCustomAlt ? alt : 50.0;
                                targetPos += (-VRageMath.Vector3D.Normalize(navGrav)) * finalHoverAlt;
                            }

                            string safeName = destName.Replace("|", " ").Replace(";", " ");
                            if (!SetNativeAiWaypoint(grid, targetPos, safeName, spd, true, false, alt, out string aiErr, flightModeTag: "NAVIGATE"))
                            {
                                AbortChainWithExplanation($"Navegación hacia '{safeName}'", aiErr);
                                return localFeedback;
                            }
                            _currentAutoMode = "NAVIGATE";
                            localFeedback.Add($"OK|Navegación LiDAR iniciada hacia '{safeName}' ({VRageMath.Vector3D.Distance(grid.WorldMatrix.Translation, targetPos):0} m)");
                        }
                        else
                        {
                            AbortChainWithExplanation($"Navegación hacia '{destName}'", $"No encontré coordenadas válidas para '{destName}'.");
                            return localFeedback;
                        }
                        break;
                    }

                    case "LEVEL":
                    {
                        queuedBlockingMotion = true;
                        if (!StartPrecisionManeuver(grid, "LEVEL", VRageMath.Vector3D.Zero, "Nave nivelada con el horizonte.", out string aiErr))
                        {
                            AbortChainWithExplanation("Nivelado", aiErr);
                            return localFeedback;
                        }
                        _currentAutoMode = "LEVEL";
                        localFeedback.Add("OK|Nivelando nave con el horizonte");
                        break;
                    }

                    case "MOVE_REL":
                    {
                        queuedBlockingMotion = true;
                        var axis = (Extract(a, "axis") ?? "up").ToLowerInvariant();
                        var metersStr = Extract(a, "meters");
                        if (string.IsNullOrEmpty(metersStr) || metersStr == "0")
                            metersStr = Extract(a, "distance");
                        double meters = double.TryParse(metersStr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double mVal) && mVal > 0 ? mVal : 20.0;

                        var ctrl = GetConstructBlocks(grid).OfType<IMyShipController>().FirstOrDefault(c => c.IsFunctional);
                        if (ctrl == null)
                        {
                            AbortChainWithExplanation("Desplazamiento relativo", "No hay cabina o control remoto operativo");
                            return localFeedback;
                        }

                        var grav = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(ctrl.GetPosition());
                        var planetUp = grav.LengthSquared() > 0.01 ? -VRageMath.Vector3D.Normalize(grav) : ctrl.WorldMatrix.Up;

                        VRageMath.Vector3D dir = axis switch
                        {
                            "backward" => ctrl.WorldMatrix.Backward,
                            "left"     => ctrl.WorldMatrix.Left,
                            "right"    => ctrl.WorldMatrix.Right,
                            "up"       => planetUp,
                            "down"     => -planetUp,
                            _          => ctrl.WorldMatrix.Forward
                        };
                        var relTarget = ctrl.GetPosition() + dir * meters;

                        if (!StartPrecisionManeuver(grid, "MOVE_REL", relTarget, $"{meters:0.#} m ({axis})", out string aiErr))
                        {
                            AbortChainWithExplanation($"Desplazamiento {meters:0}m ({axis})", aiErr);
                            return localFeedback;
                        }
                        _currentAutoMode = "MOVE_REL";
                        localFeedback.Add($"OK|Desplazando {meters:0.#} m ({axis})");
                        break;
                    }

                    case "DOCK":
                    {
                        queuedBlockingMotion = true;
                        var targetQuery = Extract(a, "target");
                        if (string.IsNullOrEmpty(targetQuery) || targetQuery == "0")
                            targetQuery = Extract(a, "name");

                        var connInfo = FindNearestDockableConnector(grid, targetQuery);
                        if (connInfo == null)
                        {
                            string msg = $"No encontré ningún conector libre compatible{(string.IsNullOrEmpty(targetQuery) || targetQuery == "0" ? "" : $" en '{targetQuery}'")}.";
                            AbortChainWithExplanation("Acoplamiento", msg);
                            return localFeedback;
                        }

                        var (cName, tGridId, pos, fwd, up) = connInfo.Value;
                        string safeName = cName.Replace("|", " ").Replace(";", " ");
                        double distToConn = VRageMath.Vector3D.Distance(grid.WorldMatrix.Translation, pos);

                        var shipSize = grid.PositionComp.WorldAABB.Size;
                        double shipMaxDim = Math.Max(shipSize.X, Math.Max(shipSize.Y, shipSize.Z));
                        double preDockStandoff = Math.Max(95.0, shipMaxDim * 1.5 + 70.0);
                        double dockFinalThreshold = Math.Max(150.0, preDockStandoff + 35.0);

                        // Fase 1 (> dockFinalThreshold): acercar con NAVIGATE hasta un punto seguro fuera de la caja de la base
                        if (distToConn > dockFinalThreshold)
                        {
                            var preDockPos = pos + (fwd * preDockStandoff);
                            if (!SetNativeAiWaypoint(grid, preDockPos, safeName, 35f, true, false, 60f, out string aiErr, flightModeTag: "NAVIGATE", targetGridId: tGridId))
                            {
                                AbortChainWithExplanation($"Aproximación a '{safeName}'", aiErr);
                                return localFeedback;
                            }
                            _mission?.PendingStepJsons.Enqueue(a);
                            _currentAutoMode = "NAVIGATE";
                            localFeedback.Add($"OK|Aproximando hacia '{safeName}' ({distToConn:0} m)");
                            break;
                        }

                        // Fase 2 (<= dockFinalThreshold): servo PID 60 Hz en tiempo real sobre el conector destino
                        var tGrid = MyEntities.GetEntityById(tGridId) as MyCubeGrid;
                        long targetConnId = tGrid?.GetFatBlocks<MyCubeBlock>()
                            .OfType<IMyShipConnector>()
                            .Where(c => c.IsWorking)
                            .OrderBy(c => VRageMath.Vector3D.DistanceSquared(c.WorldMatrix.Translation, pos))
                            .FirstOrDefault()?.EntityId ?? 0;

                        if (!StartPrecisionManeuver(grid, "DOCK_SERVO", pos, safeName, out string dockErr, targetGridId: tGridId, targetConnectorId: targetConnId))
                        {
                            AbortChainWithExplanation($"Acoplamiento con '{safeName}'", dockErr);
                            return localFeedback;
                        }
                        _currentAutoMode = "DOCK";
                        localFeedback.Add($"OK|Alineando y acoplando con '{safeName}'");
                        break;
                    }

                    case "LAND":
                    {
                        queuedBlockingMotion = true;
                        if (!StartPrecisionManeuver(grid, "LAND", VRageMath.Vector3D.Zero, "Aterrizaje", out string landErr))
                        {
                            AbortChainWithExplanation("Aterrizaje", landErr);
                            return localFeedback;
                        }
                        _currentAutoMode = "LAND";
                        localFeedback.Add("OK|Iniciando descenso de aterrizaje");
                        break;
                    }

                    case "FOLLOW":
                    {
                        var targetRaw = (Extract(a, "target") ?? "E1").Trim();
                        double dist = double.TryParse(Extract(a, "distance"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) && d > 0 ? d : 50.0;
                        double alt = double.TryParse(Extract(a, "altitude"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double al) && al > 0 ? al : 15.0;
                        bool ram = Extract(a, "ram").Equals("true", StringComparison.OrdinalIgnoreCase);
                        long targetId = 0;
                        string targetLabel = targetRaw;

                        if (_trackableEntityMap.TryGetValue(targetRaw, out var mapped))
                        {
                            targetId = mapped.entityId;
                            targetLabel = mapped.name;
                        }
                        else
                        {
                            string q = NormalizeForMatch(targetRaw);
                            var byName = _trackableEntityMap.Values.FirstOrDefault(v => NormalizeForMatch(v.name).Contains(q));
                            if (byName.entityId != 0)
                            {
                                targetId = byName.entityId;
                                targetLabel = byName.name;
                            }
                        }

                        AbortMission();
                        if (targetId == 0)
                        {
                            localFeedback.Add($"ERR|No encontré ninguna entidad rastreable '{targetRaw}' en rango.");
                            break;
                        }

                        if (StartFollowEntity(grid, targetId, targetLabel, dist, alt, out string followErr))
                            localFeedback.Add($"OK|Siguiendo a '{targetLabel}' a {dist:0} m de distancia (altitud +{alt:0} m).");
                        else
                            localFeedback.Add("ERR|" + followErr);
                        if (_activeNativeFlight != null) _activeNativeFlight.AllowCollision = ram;
                        break;
                    }

                    case "STOP":
                        StopNativeAi(grid);
                        AbortMission();
                        AddUniqueCommand("STOP");
                        break;

                    case "WELD_STEP":
                    {
                        queuedBlockingMotion = true;
                        if (_mission == null)
                            _mission = new ActiveMission
                            {
                                Goal = _lastOrderText,
                                TargetGridName = grid.DisplayName,
                                TargetGridId = grid.EntityId
                            };
                        // Comprobar que la nave puede acercarse al objetivo sin chocar
                        try
                        {
                            var shipAABB3 = grid.PositionComp.WorldAABB;
                            double shipMaxDim3 = Math.Max(shipAABB3.Size.X, Math.Max(shipAABB3.Size.Y, shipAABB3.Size.Z));
                            if (shipMaxDim3 > 30.0)
                            {
                                // Nave grande: comprobar que hay espacio alrededor del objetivo
                                var targetGrid3 = FindTarget(Extract(a, "target"), silent: true).grid;
                                if (targetGrid3 != null)
                                {
                                    var sphere3 = new VRageMath.BoundingSphereD(targetGrid3.WorldMatrix.Translation, shipMaxDim3);
                                    var nearby3 = new List<VRage.Game.Entity.MyEntity>();
                                    MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref sphere3, nearby3);
                                    foreach (var ent in nearby3)
                                    {
                                        if (!(ent is MyCubeGrid other)) continue;
                                        if (other == grid) continue;
                                        if (other == targetGrid3) continue;
                                        if (MyCubeGridGroups.Static?.Mechanical?.GetGroup(grid)?.Nodes.Any(n => n.NodeData == other) == true)
                                            continue;
                                        if (IsDockedViaConnector(grid, other)) continue;
                                        double dBox = other.PositionComp.WorldAABB.Distance(targetGrid3.WorldMatrix.Translation);
                                        if (dBox < shipMaxDim3 * 0.5)
                                        {
                                            AbortChainWithExplanation("Soldadura", $"La nave (tamaño {shipMaxDim3:0}m) no puede acercarse a '{targetGrid3.DisplayName}': obstáculo '{other.DisplayName}' a {dBox:0}m.");
                                            return localFeedback;
                                        }
                                    }
                                }
                            }
                        }
                        catch { }
                        var targetName = Extract(a, "target");
                        if (string.IsNullOrEmpty(targetName) || targetName == "0")
                            targetName = Extract(a, "name");

                        var startResult = StartAgentWeldStep(grid, targetName);
                        if (startResult.StartsWith("ERR|"))
                        {
                            AbortChainWithExplanation("Soldadura", startResult.Substring(4));
                            return localFeedback;
                        }
                        break;
                    }

                    case "GRIND_STEP":
                    {
                        queuedBlockingMotion = true;
                        if (_mission == null)
                            _mission = new ActiveMission
                            {
                                Goal = _lastOrderText,
                                TargetGridName = grid.DisplayName,
                                TargetGridId = grid.EntityId
                            };
                        // Comprobar que la nave puede acercarse al grid sin chocar
                        try
                        {
                            var shipAABB4 = grid.PositionComp.WorldAABB;
                            double shipMaxDim4 = Math.Max(shipAABB4.Size.X, Math.Max(shipAABB4.Size.Y, shipAABB4.Size.Z));
                            if (shipMaxDim4 > 30.0)
                            {
                                var targetGrid4 = FindTarget(Extract(a, "target"), silent: true).grid;
                                if (targetGrid4 != null)
                                {
                                    var sphere4 = new VRageMath.BoundingSphereD(targetGrid4.WorldMatrix.Translation, shipMaxDim4);
                                    var nearby4 = new List<VRage.Game.Entity.MyEntity>();
                                    MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref sphere4, nearby4);
                                    foreach (var ent in nearby4)
                                    {
                                        if (!(ent is MyCubeGrid other)) continue;
                                        if (other == grid) continue;
                                        if (other == targetGrid4) continue;
                                        if (MyCubeGridGroups.Static?.Mechanical?.GetGroup(grid)?.Nodes.Any(n => n.NodeData == other) == true)
                                            continue;
                                        if (IsDockedViaConnector(grid, other)) continue;
                                        double dBox = other.PositionComp.WorldAABB.Distance(targetGrid4.WorldMatrix.Translation);
                                        if (dBox < shipMaxDim4 * 0.5)
                                        {
                                            AbortChainWithExplanation("Molienda", $"La nave (tamaño {shipMaxDim4:0}m) no puede acercarse a '{targetGrid4.DisplayName}': obstáculo '{other.DisplayName}' a {dBox:0}m.");
                                            return localFeedback;
                                        }
                                    }
                                }
                            }
                        }
                        catch { }
                        var targetName = Extract(a, "target");
                        if (string.IsNullOrEmpty(targetName) || targetName == "0")
                            targetName = Extract(a, "name");

                        var startResult = StartAgentGrindStep(grid, targetName);
                        if (startResult.StartsWith("ERR|"))
                        {
                            AbortChainWithExplanation("Desmantelamiento", startResult.Substring(4));
                            return localFeedback;
                        }
                        break;
                    }

                    case "TRANSFER":
                    case "TRANSFER_CARGO":
                    case "MOVE_ITEMS":
                    case "DEPOSIT_ALL":
                    case "TAKE_ITEMS":
                    {
                        var from = (Extract(a, "from") ?? "").ToLowerInvariant();
                        var to = (Extract(a, "to") ?? "").ToLowerInvariant();
                        var dir = (Extract(a, "direction") ?? "").ToLowerInvariant();
                        var rawItem = Extract(a, "item");
                        var countStr = Extract(a, "count");
                        int count = int.TryParse(countStr, out int c) && c > 0 ? c : 0;

                        if (act == "DEPOSIT_ALL" || to == "player" || from == "player")
                        {
                            if (to == "player")
                                localFeedback.Add(GiveItemsToPlayer(grid, ResolveItemSubtype(rawItem), count > 0 ? count : 10f));
                            else
                                localFeedback.Add(DepositAllPlayerItems(grid, string.IsNullOrEmpty(to) || to == "0" || to == "ship" ? "auto" : to));
                        }
                        else if (dir == "to_ship" || dir == "to_base" || from == "base" || to == "base" || from == "ship" || to == "ship")
                        {
                            string transferDir = (dir == "to_base" || to == "base") ? "to_base" : "to_ship";
                            string sub = string.IsNullOrEmpty(rawItem) || rawItem == "0" || rawItem.Equals("ALL", StringComparison.OrdinalIgnoreCase)
                                ? "ALL"
                                : ResolveItemSubtype(rawItem);
                            int req = count > 0 ? count : 100;

                            agentObservation = ExecuteTransferCargo(grid, transferDir, sub, req);
                            if (agentObservation.Contains("failed") || agentObservation.Contains("transferred 0"))
                            {
                                AbortChainWithExplanation($"Transferencia ({transferDir}, {rawItem})", agentObservation);
                                return localFeedback;
                            }

                            if (_mission != null && _mission.PendingStepJsons.Count > 0)
                                localFeedback.Add("OK|" + agentObservation);
                            else if (_mission != null && _mission.StepCount > 1)
                                continueAgentLocally = true;
                            else
                                localFeedback.Add("OK|" + agentObservation);
                        }
                        else
                        {
                            var src = ResolveTarget(from);
                            var dst = ResolveTarget(to);
                            var srcBlock = string.IsNullOrEmpty(src.resolvedName) || src.resolvedName == "0" ? "auto" : src.resolvedName;
                            var dstBlock = string.IsNullOrEmpty(dst.resolvedName) || dst.resolvedName == "0" ? "auto" : dst.resolvedName;
                            AddUniqueCommand($"MOVE|{srcBlock}|{dstBlock}|{ResolveItemSubtype(rawItem)}|{count}");
                        }
                        break;
                    }

                    case "PRODUCE":
                    case "DISASSEMBLE":
                    case "CLEAR_QUEUE":
                    {
                        var resolved = ResolveTarget(Extract(a, "block"));
                        var blockName = string.IsNullOrEmpty(resolved.resolvedName) || resolved.resolvedName == "0" ? "auto" : resolved.resolvedName;
                        var rawItem = Extract(a, "item");
                        var countStr = Extract(a, "count");
                        var mode = (Extract(a, "mode") ?? "").ToLowerInvariant();

                        if (act == "CLEAR_QUEUE" || countStr == "0")
                        {
                            string itemSub = (string.IsNullOrEmpty(rawItem) || rawItem == "0" || rawItem.Equals("ALL", StringComparison.OrdinalIgnoreCase))
                                ? "ALL" : ResolveBlueprintSubtype(rawItem);
                            AddUniqueCommand($"CLEAR_QUEUE|{blockName}|{itemSub}");
                            break;
                        }

                        if (string.IsNullOrEmpty(countStr)) countStr = "1";
                        if (act == "DISASSEMBLE" || mode == "disassemble" || mode == "reciclar")
                        {
                            AddUniqueCommand($"DISASSEMBLE|{blockName}|{ResolveBlueprintSubtype(rawItem)}|{countStr}");
                            break;
                        }

                        var (exactBp, suggestions) = FindBestBlueprintCandidates(rawItem);
                        if (!string.IsNullOrEmpty(exactBp))
                        {
                            LearnBlueprintMapping(_lastOrderText, exactBp);
                            AddUniqueCommand($"PRODUCE|{blockName}|{exactBp}|{countStr}");
                        }
                        else if (suggestions.Count > 0)
                        {
                            var options = string.Join(", ", suggestions.Select((s, idx) => $"{idx + 1}) {s.displayName} [{s.subtypeId}]"));
                            AbortMission();
                            localFeedback.Add($"SAY|No encontré exactamente '{rawItem}', capitán. Los más parecidos disponibles son: {options}. ¿Cuál desea que fabrique?");
                        }
                        else
                        {
                            AbortMission();
                            localFeedback.Add($"ERR|No encontré ningún plano de fabricación parecido a '{rawItem}'");
                        }
                        break;
                    }

                    case "AI_MODE":
                    {
                        var mode = (Extract(a, "mode") ?? "attack").ToLowerInvariant();
                        AbortMission();

                        if (mode == "patrol" || mode == "patrulla")
                        {
                            double rad = double.TryParse(Extract(a, "radius"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double r) && r > 50 ? r : 300.0;
                            float alt = float.TryParse(Extract(a, "altitude"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float al) && al > 30 ? al : 150f;
                            var center = grid.WorldMatrix.Translation;
                            var grav = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(center);
                            var up = grav.LengthSquared() > 0.01 ? -VRageMath.Vector3D.Normalize(grav) : grid.WorldMatrix.Up;
                            var fwd = VRageMath.Vector3D.Normalize(grid.WorldMatrix.Forward - VRageMath.Vector3D.Dot(grid.WorldMatrix.Forward, up) * up);
                            var right = VRageMath.Vector3D.Cross(fwd, up);

                            var extras = new[]
                            {
                                new MyWaypointInfo("Patrol_2", center + up * alt + right * rad),
                                new MyWaypointInfo("Patrol_3", center + up * alt - fwd * rad),
                                new MyWaypointInfo("Patrol_4", center + up * alt - right * rad)
                            };
                            if (SetNativeAiWaypoint(grid, center + up * alt + fwd * rad, "Patrol_1", 40f, true, false, alt, out string aiErr, loopPatrol: true, customWaypoints: extras))
                                localFeedback.Add($"OK|Patrulla perimetral iniciada (radio {rad:0} m, altitud {alt:0} m).");
                            else
                                localFeedback.Add("ERR|" + aiErr);
                        }
                        else if (mode == "escort" || mode == "escolta")
                        {
                            float dist = float.TryParse(Extract(a, "distance"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float d) && d > 0 ? d : 60f;
                            if (SetNativeAiEscortMode(grid, 80f, dist, out string aiErr))
                                localFeedback.Add($"OK|Modo escolta activado a {dist:0} m.");
                            else
                                localFeedback.Add("ERR|" + aiErr);
                        }
                        else
                        {
                            bool attack = mode != "defend" && mode != "defensa";
                            if (SetNativeAiCombatMode(grid, attack, 100f, out string aiErr))
                                localFeedback.Add(attack
                                    ? "OK|Modo de combate ofensivo activado."
                                    : "OK|Modo de combate defensivo activado.");
                            else
                                localFeedback.Add("ERR|" + aiErr);
                        }
                        break;
                    }

                    case "LIST_BLOCKS":
                        if (!listedBlocks) { listedBlocks = true; ShowBlockList(grid.DisplayName); }
                        break;

                    case "REPORT_STATUS":
                        AbortMission();
                        localFeedback.Add("OK|" + BuildFullShipReport(grid));
                        break;

                    case "REPORT_DAMAGE":
                        AbortMission();
                        localFeedback.Add("OK|" + BuildDamageReport(grid));
                        break;

                    default:
                        AbortMission();
                        localFeedback.Add($"ERR|Acción no reconocida: {act}");
                        _ordersWithUnknownAction++;
                        break;
                }
            }

            if (commands.Count > 0)
            {
                sentToPb = SendBatchToPb(commands, grid.DisplayName);
                if (sentToPb)
                {
                    _pendingLocalNotes.Clear();
                    _pendingLocalNotes.AddRange(localFeedback);
                    if (_mission != null && (queuedBlockingMotion || _mission.PendingStepJsons.Count > 0 || continueAgentLocally))
                        _mission.WaitingForPb = true;
                    else
                        AbortMission();
                }
                else
                {
                    AbortMission();
                    localFeedback.Add("ERR|No se pudo contactar con el bloque [AI_CTRL]");
                }
            }
            else if (_activeNativeFlight != null)
            {
                // El vuelo nativo ya está en marcha en el plugin; mostrar confirmación y esperar a ProcessNativeAiFlightMonitor
                if (localFeedback.Count > 0)
                    FormatAndShowResponse(localFeedback);
            }
            else if (continueAgentLocally && _mission != null)
            {
                ScheduleAgentStep(grid, agentObservation);
            }
            else if (_mission != null && !_mission.WaitingForWeld && !_mission.WaitingForGrind)
            {
                AbortMission();
            }

            return localFeedback;
        }

        private bool SendBatchToPb(List<string> commands, string targetGrid)
        {
            if (commands == null || commands.Count == 0) return false;
            try
            {
                var (pb, grid) = FindTarget(targetGrid);
                bool inMission = _mission != null && grid != null && _mission.TargetGridId == grid.EntityId;
                if (pb == null || grid == null || (!inMission && !IsInSuitRange(grid, pb))) return false;

                if (commands.Count > MaxBatchSize)
                    commands = commands.Take(MaxBatchSize).ToList();

                var batched = string.Join(";", commands);
                pb.CustomData = batched;
                (pb as Sandbox.ModAPI.Ingame.IMyProgrammableBlock)?.TryRun("");
                _lastPb = pb;
                _lastSentPayload = batched;
                _lastSentGrid = grid.DisplayName;
                Dbg($"Enviado ({commands.Count}) a '{grid.DisplayName}': {batched}");
                return true;
            }
            catch (Exception ex) { Dbg("ERROR SendBatchToPb: " + ex); return false; }
        }

        private void AbortChainWithExplanation(string failedStepDesc, string errorDetail)
        {
            var cancelled = new List<string>();
            long gridId = _mission?.TargetGridId ?? 0;
            if (_mission != null)
            {
                while (_mission.PendingStepJsons.Count > 0)
                {
                    var raw = _mission.PendingStepJsons.Dequeue();
                    var act = GetAction(raw);
                    if (!string.IsNullOrEmpty(act)) cancelled.Add(act);
                }
            }

            string orderSnapshot = _lastOrderText;
            string shipSnapshot = _lastShipSummary;
            AbortMission();

            if (gridId != 0 && MyEntities.GetEntityById(gridId) is MyCubeGrid abortGrid)
                StartPrecisionManeuver(abortGrid, "LEVEL", VRageMath.Vector3D.Zero, "", out _);

            string cancelNote = cancelled.Count > 0
                ? $" | Pasos posteriores cancelados: {string.Join(" -> ", cancelled)}"
                : "";
            string report = $"Fallo en '{failedStepDesc}': {errorDetail}{cancelNote}";
            Dbg("[chain-fail] " + report);

            Task.Run(() =>
            {
                string explanation = NarrateExecution(orderSnapshot, report, shipSnapshot);
                _outputQueue.Enqueue((explanation, null));
            });
        }

        private string ExecuteTransferCargo(MyCubeGrid droneGrid, string direction, string itemSubtype, int count)
        {
            var connectedConn = GetConstructBlocks(droneGrid).OfType<IMyShipConnector>()
                .FirstOrDefault(c => c.Status == MyShipConnectorStatus.Connected);
            var otherGrid = connectedConn?.OtherConnector?.CubeGrid as MyCubeGrid;
            if (otherGrid == null)
                return "TRANSFER_CARGO failed: ship is not docked to any grid.";

            var srcGrid = direction == "to_base" ? droneGrid : otherGrid;
            var dstGrid = direction == "to_base" ? otherGrid : droneGrid;

            var needed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [itemSubtype] = count };
            int movedTypes = PullComponentsFromBaseToDrone(srcGrid, dstGrid, needed);

            _inventoryCache.Remove(droneGrid.EntityId);
            _inventoryCache.Remove(otherGrid.EntityId);

            double maxSafeT = GetMaxSafeLoadableMassKg(droneGrid) / 1000.0;
            double curT = (droneGrid.Physics?.Mass ?? 0.0) / 1000.0;

            return movedTypes > 0
                ? $"TRANSFER_CARGO completed ({direction}, item={itemSubtype}, requested={count}). Ship mass now {curT:0.1}t (safe lift limit {maxSafeT:0.1}t)."
                : $"TRANSFER_CARGO transferred 0 items (either '{itemSubtype}' is out of stock on '{srcGrid.DisplayName}' or ship reached 85% lift limit {maxSafeT:0.1}t).";
        }

        private static int PullComponentsFromBaseToDrone(MyCubeGrid baseGrid, MyCubeGrid droneGrid, Dictionary<string, int> needed)
        {
            var droneTargets = GetConstructBlocks(droneGrid)
                .Where(b => b.HasInventory && (b is IMyCargoContainer || b is IMyShipWelder))
                .Select(b => b.GetInventory(0) as IMyInventory)
                .Where(inv => inv != null && !inv.IsFull)
                .ToList();

            if (droneTargets.Count == 0) return 0;

            double maxSafeMassKg = GetMaxSafeLoadableMassKg(droneGrid);
            double currentMassKg = droneGrid.Physics?.Mass ?? 0.0;
            bool hitWeightLimit = false;

            int typesFilled = 0;
            foreach (var kv in needed)
            {
                if (currentMassKg >= maxSafeMassKg) { hitWeightLimit = true; break; }

                string compSub = kv.Key;
                bool isAll = compSub.Equals("ALL", StringComparison.OrdinalIgnoreCase);
                MyFixedPoint remaining = isAll ? MyFixedPoint.MaxValue : (MyFixedPoint)(kv.Value + 5);

                foreach (var srcBlock in GetConstructBlocks(baseGrid))
                {
                    if (remaining <= 0 || currentMassKg >= maxSafeMassKg) break;
                    if (!srcBlock.HasInventory) continue;

                    for (int invIdx = 0; invIdx < srcBlock.InventoryCount && remaining > 0 && currentMassKg < maxSafeMassKg; invIdx++)
                    {
                        var srcInv = srcBlock.GetInventory(invIdx) as IMyInventory;
                        if (srcInv == null) continue;

                        for (int i = srcInv.ItemCount - 1; i >= 0 && remaining > 0 && currentMassKg < maxSafeMassKg; i--)
                        {
                            var it = srcInv.GetItemAt(i);
                            if (it == null) continue;
                            if (!isAll &&
                                !it.Value.Type.SubtypeId.Equals(compSub, StringComparison.OrdinalIgnoreCase) &&
                                it.Value.Type.SubtypeId.IndexOf(compSub, StringComparison.OrdinalIgnoreCase) < 0)
                                continue;

                            double unitMassKg = 1.0;
                            var physDef = Sandbox.Definitions.MyDefinitionManager.Static?.GetPhysicalItemDefinition(it.Value.Type);
                            if (physDef != null && physDef.Mass > 0f)
                                unitMassKg = physDef.Mass;

                            double freeMassKg = maxSafeMassKg - currentMassKg;
                            int maxUnitsByWeight = (int)Math.Floor(freeMassKg / unitMassKg);
                            if (maxUnitsByWeight <= 0)
                            {
                                hitWeightLimit = true;
                                break;
                            }

                            MyFixedPoint toMove = it.Value.Amount < remaining ? it.Value.Amount : remaining;
                            if ((double)toMove > maxUnitsByWeight)
                            {
                                toMove = (MyFixedPoint)maxUnitsByWeight;
                                hitWeightLimit = true;
                            }

                            foreach (var dstInv in droneTargets)
                            {
                                if (dstInv.IsFull) continue;
                                if (srcInv.TransferItemTo(dstInv, i, null, true, toMove))
                                {
                                    if (!isAll) remaining -= toMove;
                                    currentMassKg += (double)toMove * unitMassKg;
                                    typesFilled++;
                                    break;
                                }
                            }
                        }
                    }
                }
            }

            if (hitWeightLimit)
                Dbg($"[weight-limit] Carga detenida al alcanzar el 85% de sustentación ({currentMassKg / 1000.0:0.1} t / {(maxSafeMassKg / 0.85) / 1000.0:0.1} t máx)");

            return typesFilled;
        }

        private void PollStateFromLastPb()
        {
            try
            {
                if (_lastPb == null || _lastPb.CubeGrid == null) return;
                var pbData = _lastPb.CustomData;
                if (string.IsNullOrEmpty(pbData) || !pbData.StartsWith("RES|")) return;

                _lastPb.CustomData = "";
                Dbg($"RES recibido: {pbData}");

                var rawEntries = pbData.Substring(4).Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
                bool hasBusy = false;
                bool hasDone = false;
                bool hasFail = false;

                var normalizedEntries = new List<string>();
                foreach (var entry in rawEntries)
                {
                    if (entry.StartsWith("BUSY|")) { hasBusy = true; normalizedEntries.Add("OK|" + entry.Substring(5)); }
                    else if (entry.StartsWith("DONE|")) { hasDone = true; normalizedEntries.Add("OK|" + entry.Substring(5)); }
                    else if (entry.StartsWith("FAIL|")) { hasFail = true; normalizedEntries.Add("ERR|" + entry.Substring(5)); }
                    else if (entry.StartsWith("OK|"))   { hasDone = true; normalizedEntries.Add(entry); }
                    else if (entry.StartsWith("ERR|"))  { hasFail = true; normalizedEntries.Add(entry); }
                }

                bool maneuverFinished = (hasDone || hasFail) && !hasBusy;
                if (maneuverFinished)
                {
                    _currentAutoMode = "NONE";
                    if (_activeNativeFlight == null && _lastPb.CubeGrid is MyCubeGrid finishedGrid)
                        StopNativeAi(finishedGrid);
                }

                var combined = new List<string>(_pendingLocalNotes);
                _pendingLocalNotes.Clear();
                combined.AddRange(normalizedEntries);

                if (_lastPb?.CubeGrid != null && !string.IsNullOrEmpty(_lastOrderText))
                {
                    RecordChatTurn(_lastPb.CubeGrid.EntityId, _lastOrderText,
                        $"{_lastPlanJson} -> {string.Join(" | ", normalizedEntries)}");
                }

                if (_mission != null && _mission.WaitingForPb)
                {
                    if (hasBusy && !hasDone && !hasFail)
                    {
                        FormatAndShowResponse(combined);
                        return;
                    }

                    _mission.WaitingForPb = false;

                    if (hasFail)
                    {
                        string errText = string.Join("; ", normalizedEntries.Where(e => e.StartsWith("ERR|")).Select(e => e.Substring(4)));
                        AbortChainWithExplanation(_currentAutoMode != "NONE" ? _currentAutoMode : "Ejecución en nave", errText);
                        return;
                    }

                    while (_mission != null && _mission.PendingStepJsons.Count > 0 && !_mission.WaitingForPb && !_mission.WaitingForWeld && !_mission.WaitingForGrind)
                    {
                        if (!(_lastPb.CubeGrid is MyCubeGrid nextGrid)) break;
                        string nextStepJson = _mission.PendingStepJsons.Dequeue();
                        Dbg($"[chain] Siguiente paso en cola ({_mission.PendingStepJsons.Count} restantes): {nextStepJson}");
                        var chainRes = ExecuteSinglePlanStep($"[{nextStepJson}]", nextGrid, out bool chainSent);
                        if (!chainSent && chainRes.Count > 0)
                            FormatAndShowResponse(chainRes);
                        if (chainSent || _mission == null || _mission.WaitingForWeld || _mission.WaitingForGrind)
                            return;
                    }

                    bool needsReActDecision = combined.Any(e => e.StartsWith("OBS|"));
                    if (needsReActDecision && _lastPb.CubeGrid is MyCubeGrid activeGrid)
                    {
                        ScheduleAgentStep(activeGrid, string.Join(" | ", combined));
                        return;
                    }

                    AbortMission();
                    FormatAndShowResponse(combined);
                    return;
                }

                if (_mission == null || (!_mission.WaitingForWeld && !_mission.WaitingForGrind))
                    FormatAndShowResponse(combined);
            }
            catch (Exception ex) { Dbg("ERROR PollStateFromLastPb: " + ex); }
        }

        private void FormatAndShowResponse(List<string> allEntries)
        {
            var oks = new List<string>();
            var errs = new List<string>();

            foreach (var entry in allEntries)
            {
                var idx = entry.IndexOf('|');
                if (idx < 0) continue;

                var status = entry.Substring(0, idx);
                var detail = entry.Substring(idx + 1).Trim();

                if (status == "NONE" || status == "SAY")
                {
                    ShowChat(detail);
                    return;
                }
                if (status == "OK") oks.Add(detail);
                else if (status == "ERR") errs.Add(detail);
            }

            if (oks.Count == 0 && errs.Count == 0) return;

            if (errs.Count == 0)
            {
                string quick = oks.Count == 1
                    ? $"Afirmativo, capitán. {oks[0]}."
                    : $"Afirmativo, capitán: {string.Join("; ", oks.Take(4))}{(oks.Count > 4 ? $" y {oks.Count - 4} más" : "")}.";
                ShowChat(quick);
                return;
            }

            var summaryParts = new List<string>();
            if (oks.Count > 0) summaryParts.Add("Completado: " + string.Join("; ", oks));
            if (errs.Count > 0) summaryParts.Add("Errores: " + string.Join("; ", errs));

            string rawResults = string.Join(" | ", summaryParts);
            string orderSnapshot = _lastOrderText;
            string shipSnapshot = _lastShipSummary;

            Task.Run(() =>
            {
                string narrated = NarrateExecution(orderSnapshot, rawResults, shipSnapshot);
                _outputQueue.Enqueue((narrated, null));
            });
        }

        private MyCubeBlock FindBlockByCodeOrName(MyCubeGrid grid, string codeOrName)
        {
            if (!string.IsNullOrWhiteSpace(codeOrName) && _blockCodeToId.TryGetValue(codeOrName, out long entityId))
            {
                foreach (var b in GetConstructBlocks(grid))
                    if (b.EntityId == entityId) return b;
            }
            return FindBlockInGrid(grid, codeOrName);
        }

        private MyCubeBlock FindBlockInGrid(MyCubeGrid grid, string name)
        {
            foreach (var b in GetConstructBlocks(grid))
            {
                var tb = b as IMyTerminalBlock;
                if (tb != null && (tb.CustomName ?? "").Equals(name, StringComparison.OrdinalIgnoreCase))
                    return b;
            }
            foreach (var b in GetConstructBlocks(grid))
            {
                string subtype = "";
                try { subtype = b.BlockDefinition.Id.SubtypeName ?? ""; } catch { }
                if (subtype.Equals(name, StringComparison.OrdinalIgnoreCase))
                    return b;
            }
            foreach (var b in GetConstructBlocks(grid))
            {
                var tb = b as IMyTerminalBlock;
                if (tb != null && (tb.CustomName ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
                    return b;
            }
            return null;
        }

        private static readonly string LearnedTargetsPath =
            System.IO.Path.Combine(PluginDir, "learned_targets.json");

        private static Dictionary<string, string> _learnedTargets;

        private static Dictionary<string, string> GetLearnedTargets()
        {
            if (_learnedTargets != null) return _learnedTargets;
            _learnedTargets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (System.IO.File.Exists(LearnedTargetsPath))
                {
                    foreach (var line in System.IO.File.ReadAllLines(LearnedTargetsPath))
                    {
                        var sep = line.IndexOf('=');
                        if (sep > 0)
                        {
                            var k = line.Substring(0, sep).Trim();
                            var v = line.Substring(sep + 1).Trim();
                            if (!string.IsNullOrEmpty(k) && !string.IsNullOrEmpty(v))
                                _learnedTargets[k] = v;
                        }
                    }
                }
            }
            catch { }
            return _learnedTargets;
        }

        private static void LearnTargetMapping(string queryName, string resolvedBlockOrGroupName)
        {
            if (string.IsNullOrWhiteSpace(queryName) || string.IsNullOrWhiteSpace(resolvedBlockOrGroupName)) return;
            string key = NormalizeForMatch(queryName);
            if (key.Length < 3) return;

            var learned = GetLearnedTargets();
            if (learned.TryGetValue(key, out var existing) &&
                existing.Equals(resolvedBlockOrGroupName, StringComparison.OrdinalIgnoreCase))
                return;

            learned[key] = resolvedBlockOrGroupName;
            try
            {
                var lines = learned.Select(kv => $"{kv.Key}={kv.Value}");
                System.IO.File.WriteAllLines(LearnedTargetsPath, lines);
                Dbg($"[learn] Aprendido objetivo: '{key}' -> '{resolvedBlockOrGroupName}'");
            }
            catch { }
        }

        private (MyCubeBlock exactBlock, string exactGroup, List<(string name, string code, long entityId)> suggestions)
            FindBestTargetCandidates(MyCubeGrid grid, string rawQuery, string requiredMethod = null)
        {
            var emptySuggestions = new List<(string, string, long)>();
            if (string.IsNullOrWhiteSpace(rawQuery)) return (null, null, emptySuggestions);

            var direct = FindBlockByCodeOrName(grid, rawQuery);
            if (direct != null) return (direct, null, emptySuggestions);

            string cleanQuery = NormalizeForMatch(rawQuery);
            if (GetLearnedTargets().TryGetValue(cleanQuery, out var learnedName))
            {
                var learnedGrp = GetGridGroups(grid).FirstOrDefault(
                    g => g != null && g.Name.Equals(learnedName, StringComparison.OrdinalIgnoreCase));
                if (learnedGrp != null) return (null, learnedGrp.Name, emptySuggestions);

                var learnedBlk = FindBlockInGrid(grid, learnedName);
                if (learnedBlk != null) return (learnedBlk, null, emptySuggestions);
            }

            string reqIface = null;
            if (!string.IsNullOrEmpty(requiredMethod))
                MethodCatalog.TryGetValue(requiredMethod, out reqIface);

            var tokens = cleanQuery.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                                   .Where(t => t.Length >= 3)
                                   .ToList();

            var scored = new List<(int score, string name, string code, long id, MyCubeBlock block, bool isGroup)>();

            foreach (var grp in GetGridGroups(grid))
            {
                if (grp == null || string.IsNullOrEmpty(grp.Name)) continue;
                string gNorm = NormalizeForMatch(grp.Name);
                int score = 0;
                if (gNorm.Contains(cleanQuery)) score += 85;
                foreach (var tok in tokens)
                    if (gNorm.Contains(tok)) score += 40;

                if (score > 0)
                    scored.Add((score, grp.Name, "Grupo", 0, null, true));
            }

            foreach (var b in GetConstructBlocks(grid))
            {
                var tb = b as IMyTerminalBlock;
                if (tb == null || IsProtectedPb(b)) continue;
                if (reqIface != null && !BlockImplementsInterface(b, reqIface)) continue;

                string sub = "";
                try { sub = b.BlockDefinition.Id.SubtypeName ?? ""; } catch { }
                string name = string.IsNullOrEmpty(tb.CustomName) ? sub : tb.CustomName;
                string nNorm = NormalizeForMatch($"{name} {sub}");

                int score = 0;
                if (nNorm.Contains(cleanQuery)) score += 80;
                foreach (var tok in tokens)
                {
                    if (nNorm.Contains(tok)) score += 35;
                    else if (Levenshtein(tok, NormalizeForMatch(name)) <= 2) score += 25;
                }

                if (score == 0 && reqIface != null && tokens.Any(t =>
                    (t.Contains("misil") || t.Contains("cohete") || t.Contains("rocket")) && sub.IndexOf("Missile", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    (t.Contains("piston") && b is IMyPistonBase) ||
                    (t.Contains("rotor") && b is IMyMotorStator)))
                {
                    score += 45;
                }

                if (score > 0)
                {
                    string code = _blockCodeToId.FirstOrDefault(kv => kv.Value == b.EntityId).Key ?? b.EntityId.ToString();
                    scored.Add((score, name, code, b.EntityId, b, false));
                }
            }

            scored.Sort((a, b) => b.score.CompareTo(a.score));

            if (scored.Count == 1 && scored[0].score >= 60)
            {
                LearnTargetMapping(rawQuery, scored[0].name);
                return scored[0].isGroup
                    ? (null, scored[0].name, emptySuggestions)
                    : (scored[0].block, null, emptySuggestions);
            }

            if (scored.Count > 1 && scored[0].score >= 75 && scored[0].score - scored[1].score >= 30)
            {
                LearnTargetMapping(rawQuery, scored[0].name);
                return scored[0].isGroup
                    ? (null, scored[0].name, emptySuggestions)
                    : (scored[0].block, null, emptySuggestions);
            }

            var top = scored.Take(4).Select(s => (s.name, s.code, s.id)).ToList();
            return (null, null, top);
        }

        private static bool BlockImplementsInterface(MyCubeBlock block, string interfaceName)
        {
            foreach (var iface in block.GetType().GetInterfaces())
                if (iface.Name == interfaceName) return true;
            return false;
        }

        private bool ValidateInvoke(MyCubeGrid grid, string blockName, string method, out string error)
        {
            error = null;
            var block = FindBlockByCodeOrName(grid, blockName);
            if (block == null)
            {
                error = $"Bloque '{blockName}' no encontrado en '{grid.DisplayName}'";
                return false;
            }
            if (!MethodCatalog.TryGetValue(method, out var ifaceName))
            {
                error = $"Método '{method}' desconocido";
                return false;
            }
            if (!BlockImplementsInterface(block, ifaceName))
            {
                var sub = "";
                try { sub = block.BlockDefinition.Id.SubtypeName ?? ""; } catch { }
                error = $"Bloque '{blockName}' ({sub}) no soporta '{method}'";
                return false;
            }
            return true;
        }

        private void ShowBlockList(string targetGrid)
        {
            try
            {
                var (pb, grid) = FindTarget(targetGrid);
                if (grid == null)
                {
                    Dbg($"LIST_BLOCKS: no se encontró grid (target='{targetGrid ?? "(auto)"}')");
                    ShowChat("No se encontró la grid objetivo");
                    return;
                }

                var blocks = new List<(string name, string subtype, bool? enabled, bool isControl)>();
                foreach (var b in GetConstructBlocks(grid))
                {
                    var tb = b as IMyTerminalBlock;
                    if (tb == null) continue;
                    string subtype = "?";
                    try { subtype = b.BlockDefinition.Id.SubtypeName ?? "?"; } catch { }
                    string name = string.IsNullOrEmpty(tb.CustomName) ? subtype : tb.CustomName;
                    bool? enabled = null;
                    var func = b as IMyFunctionalBlock;
                    if (func != null) enabled = func.Enabled;
                    bool isControl = IsProtectedPb(b);
                    blocks.Add((name, subtype, enabled, isControl));
                }

                Dbg($"LIST_BLOCKS: grid '{grid.DisplayName}', {blocks.Count} bloques");
                ShowChat($"Bloques en '{grid.DisplayName}' ({blocks.Count}):");

                int n = 0;
                foreach (var (name, subtype, enabled, isControl) in blocks)
                {
                    n++;
                    if (n > 15) { ShowChat($"... y {blocks.Count - 15} más"); break; }
                    string state;
                    if (enabled == null) state = "(no funcional)";
                    else state = enabled.Value ? "ON" : "OFF";
                    if (isControl) state += " [CONTROL]";
                    ShowChat($"{n}. {name} [{subtype}] {state}");
                }
            }
            catch (Exception ex) { Dbg("ERROR ShowBlockList: " + ex); }
        }

        private static bool MatchesCategory(string[] orderTokens, params string[] roots)
        {
            foreach (var tok in orderTokens)
            {
                if (tok.Length < 3) continue;
                foreach (var root in roots)
                {
                    if (tok.Contains(root) || root.Contains(tok)) return true;
                    if (tok.Length >= 5 && root.Length >= 5 && Levenshtein(tok, root) <= 1) return true;
                }
            }
            return false;
        }

        private static (string name, long targetGridId, VRageMath.Vector3D pos, VRageMath.Vector3D fwd, VRageMath.Vector3D up)?
            FindNearestDockableConnector(MyCubeGrid myGrid, string query, double maxRange = 1500.0)
        {
            var myPos = myGrid.WorldMatrix.Translation;
            string q = NormalizeForMatch(query ?? "");
            if (q == "0" || q == "auto" || q == "conector" || q == "connector") q = "";

            var myBlocks = GetConstructBlocks(myGrid).ToList();
            var myConns = myBlocks.OfType<IMyShipConnector>().Where(c => c.IsFunctional).ToList();
            if (myConns.Count == 0) return null;

            if (!string.IsNullOrEmpty(q) && myConns.Any(c => NormalizeForMatch(c.CustomName ?? "").Contains(q)))
                q = "";

            var myCockpit = myBlocks.OfType<IMyShipController>().FirstOrDefault(c => c.CanControlShip)
                            ?? myBlocks.OfType<IMyShipController>().FirstOrDefault();

            var gravVec = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(myPos);
            bool inGravity = gravVec.LengthSquared() > 0.01;
            var planetUp = inGravity ? -VRageMath.Vector3D.Normalize(gravVec) : VRageMath.Vector3D.Up;

            var myVertComps = new List<double>();
            foreach (var c in myConns)
            {
                if (myCockpit != null)
                {
                    var localFwd = VRageMath.Vector3D.TransformNormal(
                        c.WorldMatrix.Forward, VRageMath.MatrixD.Transpose(myCockpit.WorldMatrix));
                    myVertComps.Add(localFwd.Y);
                }
                else
                {
                    myVertComps.Add(inGravity ? VRageMath.Vector3D.Dot(c.WorldMatrix.Forward, planetUp) : 0.0);
                }
            }

            var candidates = new List<(double dist, string name, long gridId, VRageMath.Vector3D pos, VRageMath.Vector3D fwd, VRageMath.Vector3D up)>();
            long playerId = Sandbox.Game.World.MySession.Static?.LocalPlayerId ?? 0;

            foreach (var ent in Sandbox.Game.Entities.MyEntities.GetEntities())
            {
                if (!(ent is MyCubeGrid otherGrid) || otherGrid == myGrid) continue;
                if (MyCubeGridGroups.Static?.Mechanical?.GetGroup(myGrid)?.Nodes.Any(n => n.NodeData == otherGrid) == true)
                    continue;

                string gridNorm = NormalizeForMatch(otherGrid.DisplayName);
                foreach (var b in otherGrid.GetFatBlocks<MyCubeBlock>())
                {
                    if (!(b is IMyShipConnector conn) || !conn.IsWorking) continue;
                    if (conn.Status == MyShipConnectorStatus.Connected) continue;

                    var rel = b.GetUserRelationToOwner(playerId);
                    if (rel == VRage.Game.MyRelationsBetweenPlayerAndBlock.Enemies) continue;

                    if (inGravity)
                    {
                        double targetUpDot = VRageMath.Vector3D.Dot(conn.WorldMatrix.Forward, planetUp);
                        bool anyCompatible = myVertComps.Any(vc => Math.Abs(vc + targetUpDot) <= 0.45);
                        if (!anyCompatible) continue;
                    }

                    string cName = string.IsNullOrEmpty(conn.CustomName) ? otherGrid.DisplayName : $"{otherGrid.DisplayName} - {conn.CustomName}";
                    string cNorm = NormalizeForMatch(cName);
                    if (!string.IsNullOrEmpty(q) && !cNorm.Contains(q) && !gridNorm.Contains(q))
                        continue;

                    double dist = VRageMath.Vector3D.Distance(myPos, conn.WorldMatrix.Translation);
                    if (dist <= maxRange)
                        candidates.Add((dist, cName, otherGrid.EntityId, conn.WorldMatrix.Translation, conn.WorldMatrix.Forward, conn.WorldMatrix.Up));
                }
            }

            // Si tras llegar a un GPS/destino el nombre pasado por el LLM no coincide con la rejilla,
            // tomar el conector libre compatible más cercano en el área de llegada (< 400 m)
            if (candidates.Count == 0 && !string.IsNullOrEmpty(q))
                return FindNearestDockableConnector(myGrid, "", 400.0);

            if (candidates.Count == 0) return null;
            var best = candidates.OrderBy(c => c.dist).First();
            return (best.name, best.gridId, best.pos, best.fwd, best.up);
        }

        private static (VRageMath.Vector3D worldPos, VRageMath.Vector3D approachNormal)?
            FindNextWeldableBlock(
                MyCubeGrid droneGrid,
                MyCubeGrid targetGrid,
                out Dictionary<string, int> missingComponents,
                VRageMath.Vector3I? onlyAtGridPos = null)
        {
            missingComponents = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            var welders = GetConstructBlocks(droneGrid).OfType<IMyShipWelder>().Where(w => w.IsFunctional).ToList();
            var welderCenter = welders.Count > 0
                ? welders.Aggregate(VRageMath.Vector3D.Zero, (acc, w) => acc + w.WorldMatrix.Translation) / welders.Count
                : droneGrid.WorldMatrix.Translation;

            var gridCenter = targetGrid.PositionComp.WorldVolume.Center;
            var candidates = new List<(double score, VRageMath.Vector3D pos, VRageMath.Vector3D normal, VRage.Game.ModAPI.IMySlimBlock slim, bool isProjected)>();

            foreach (VRage.Game.ModAPI.IMySlimBlock slim in targetGrid.GetBlocks())
            {
                if (slim.IsFullIntegrity) continue;
                if (onlyAtGridPos.HasValue && slim.Position != onlyAtGridPos.Value) continue;

                var wPos = targetGrid.GridIntegerToWorld(slim.Position);
                double distToWelder = VRageMath.Vector3D.Distance(welderCenter, wPos);
                double distFromCenter = VRageMath.Vector3D.Distance(gridCenter, wPos);

                double score = distToWelder - (distFromCenter * 0.35);
                var normal = wPos - gridCenter;
                normal = normal.LengthSquared() > 0.01 ? VRageMath.Vector3D.Normalize(normal) : VRageMath.Vector3D.Up;
                candidates.Add((score, wPos, normal, slim, false));
            }

            if (candidates.Count == 0)
            {
                var projBlocks = new List<VRage.Game.ModAPI.IMySlimBlock>();
                foreach (var b in targetGrid.GetFatBlocks<MyCubeBlock>())
                {
                    if (!(b is Sandbox.ModAPI.IMyProjector proj) || !proj.IsWorking || proj.ProjectedGrid == null) continue;
                    projBlocks.Clear();
                    proj.ProjectedGrid.GetBlocks(projBlocks);
                    foreach (var pSlim in projBlocks)
                    {
                        if (onlyAtGridPos.HasValue && pSlim.Position != onlyAtGridPos.Value) continue;
                        if (proj.CanBuild(pSlim, true) != Sandbox.ModAPI.BuildCheckResult.OK) continue;

                        var wPos = proj.ProjectedGrid.GridIntegerToWorld(pSlim.Position);
                        double distToWelder = VRageMath.Vector3D.Distance(welderCenter, wPos);
                        double distFromCenter = VRageMath.Vector3D.Distance(gridCenter, wPos);
                        double score = distToWelder - (distFromCenter * 0.35);
                        var normal = wPos - gridCenter;
                        normal = normal.LengthSquared() > 0.01 ? VRageMath.Vector3D.Normalize(normal) : VRageMath.Vector3D.Up;
                        candidates.Add((score, wPos, normal, pSlim, true));
                    }
                }
            }

            if (candidates.Count == 0) return null;

            var best = candidates.OrderBy(c => c.score).First();
            best.slim.GetMissingComponents(missingComponents);
            if (best.isProjected && missingComponents.Count == 0)
            {
                var def = best.slim.BlockDefinition as Sandbox.Definitions.MyCubeBlockDefinition;
                if (def?.Components != null && def.Components.Length > 0)
                    missingComponents[def.Components[0].Definition.Id.SubtypeName] = def.Components[0].Count;
            }

            return (best.pos, best.normal);
        }

        private static double GetMaxSafeLoadableMassKg(MyCubeGrid droneGrid)
        {
            if (droneGrid == null || droneGrid.Physics == null) return double.MaxValue;

            var gravVec = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(droneGrid.WorldMatrix.Translation);
            double gravMag = gravVec.Length();
            if (gravMag < 0.1) return double.MaxValue;

            var upDir = -VRageMath.Vector3D.Normalize(gravVec);
            double maxUpThrustN = 0.0;
            foreach (var b in GetConstructBlocks(droneGrid))
            {
                if (b is IMyThrust t && t.Enabled && t.IsFunctional)
                {
                    double align = VRageMath.Vector3D.Dot(t.WorldMatrix.Backward, upDir);
                    if (align > 0.2)
                        maxUpThrustN += t.MaxEffectiveThrust * align;
                }
            }

            if (maxUpThrustN <= 1.0) return double.MaxValue;
            return (maxUpThrustN * 0.85) / gravMag;
        }

        // Comprueba que la nave (bounding box) cabe en la ruta entre start y end.
        // Detecta obstáculos (otros grids) y puertas de hangar más estrechas que la nave.
        // Devuelve null si cabe, o un mensaje de error si no.
        private static string CheckShipFitsRoute(MyCubeGrid grid, VRageMath.Vector3D start, VRageMath.Vector3D end)
        {
            if (grid == null || grid.Physics == null) return null;

            try
            {
                var shipAABB = grid.PositionComp.WorldAABB;
                double shipWidth = shipAABB.Size.X;
                double shipHeight = shipAABB.Size.Y;
                double shipDepth = shipAABB.Size.Z;
                double shipMaxDim = Math.Max(shipWidth, Math.Max(shipHeight, shipDepth));

                if (shipMaxDim < 12.0) return null;

                var grav = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(start);
                bool inPlanetGravity = grav.LengthSquared() > 0.01;
                // En planeta, BuildSafePlanetPath eleva la ruta por encima del relieve, así que solo validamos espacio libre
                if (inPlanetGravity) return null;

                double dist = VRageMath.Vector3D.Distance(start, end);
                int samples = Math.Max(2, Math.Min(50, (int)(dist / 25.0)));
                for (int i = 1; i < samples; i++)
                {
                    double t = (double)i / samples;
                    VRageMath.Vector3D samplePt = VRageMath.Vector3D.Lerp(start, end, t);

                    // Ignorar zona de salida (60m) y zona de llegada (80m)
                    if (VRageMath.Vector3D.Distance(start, samplePt) < 60.0) continue;
                    if (VRageMath.Vector3D.Distance(end, samplePt) < 80.0) continue;

                    var sphere = new VRageMath.BoundingSphereD(samplePt, shipMaxDim * 0.5);
                    var nearby = new List<VRage.Game.Entity.MyEntity>();
                    MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref sphere, nearby);
                    foreach (var ent in nearby)
                    {
                        if (!(ent is MyCubeGrid other)) continue;
                        if (other == grid) continue;
                        if (MyCubeGridGroups.Static?.Mechanical?.GetGroup(grid)?.Nodes.Any(n => n.NodeData == other) == true)
                            continue;
                        if (IsDockedViaConnector(grid, other)) continue;

                        double dBox = other.PositionComp.WorldAABB.Distance(samplePt);
                        if (dBox < shipMaxDim * 0.3)
                        {
                            var doors = other.GetFatBlocks<MyCubeBlock>().OfType<Sandbox.ModAPI.IMyDoor>().Where(d => d.IsFunctional).ToList();
                            if (doors.Count > 0)
                            {
                                double doorWidth = EstimateDoorOpening(doors);
                                if (doorWidth > 0 && shipMaxDim > doorWidth)
                                    return $"La nave ({shipWidth:0}x{shipHeight:0}x{shipDepth:0}m) no cabe por la puerta de '{other.DisplayName}' (ancho ~{doorWidth:0}m).";
                            }
                            else
                            {
                                return $"La nave (tamaño {shipMaxDim:0}m) encuentra el obstáculo '{other.DisplayName}' en ruta a {dBox:0}m.";
                            }
                        }
                    }
                }
                return null;
            }
            catch { return null; }
        }

        // Estima el ancho de la apertura de un conjunto de puertas
        private static double EstimateDoorOpening(List<Sandbox.ModAPI.IMyDoor> doors)
        {
            if (doors == null || doors.Count == 0) return 0;
            try
            {
                // Buscar la distancia máxima entre los centros de las puertas (aproximación)
                double minX = double.MaxValue, maxX = double.MinValue;
                double minY = double.MaxValue, maxY = double.MinValue;
                double minZ = double.MaxValue, maxZ = double.MinValue;
                foreach (var d in doors)
                {
                    var p = d.GetPosition();
                    if (p.X < minX) minX = p.X;
                    if (p.X > maxX) maxX = p.X;
                    if (p.Y < minY) minY = p.Y;
                    if (p.Y > maxY) maxY = p.Y;
                    if (p.Z < minZ) minZ = p.Z;
                    if (p.Z > maxZ) maxZ = p.Z;
                }
                double dx = maxX - minX;
                double dy = maxY - minY;
                double dz = maxZ - minZ;
                // El ancho de la apertura es la dimensión más pequeña (la puerta es una "pared" con 2 dimensiones)
                double[] dims = { dx, dy, dz };
                Array.Sort(dims);
                // La más pequeña es el grosor, la mediana es el ancho de la apertura
                return dims[1];
            }
            catch { return 0; }
        }

        private static NavWaypoint FindBestNavigationWaypoint(MyCubeGrid grid, string queryName, string targetType = null)
        {
            var waypoints = GetActiveNavigationWaypoints(grid).ToList();

            // Incluir también las rejillas aliadas/propias cercanas por su nombre real (ej. 'base')
            if (grid != null)
            {
                var myPos = grid.WorldMatrix.Translation;
                long playerId = Sandbox.Game.World.MySession.Static?.LocalPlayerId ?? 0;
                foreach (var ent in MyEntities.GetEntities())
                {
                    if (!(ent is MyCubeGrid other) || other == grid || string.IsNullOrWhiteSpace(other.DisplayName)) continue;
                    double d = VRageMath.Vector3D.Distance(myPos, other.WorldMatrix.Translation);
                    if (d > 10000.0) continue;

                    bool isAlly = other.GetFatBlocks<MyCubeBlock>().Any(b =>
                        b.OwnerId != 0 &&
                        (b.GetUserRelationToOwner(playerId) == VRage.Game.MyRelationsBetweenPlayerAndBlock.Owner ||
                         b.GetUserRelationToOwner(playerId) == VRage.Game.MyRelationsBetweenPlayerAndBlock.Friends));

                    waypoints.Add(new NavWaypoint
                    {
                        Name = other.DisplayName,
                        GridName = other.DisplayName,
                        Type = "Grid",
                        Coords = other.PositionComp.WorldAABB.Center,
                        Relation = isAlly ? "Ally" : "Neutral"
                    });
                }
            }

            if (waypoints.Count == 0 || string.IsNullOrWhiteSpace(queryName)) return null;
            if (!string.IsNullOrEmpty(targetType))
            {
                var filtered = waypoints.Where(w => w.Type != null && w.Type.Equals(targetType, StringComparison.OrdinalIgnoreCase)).ToList();
                if (filtered.Count > 0) waypoints = filtered;
            }

            string qNorm = NormalizeForMatch(queryName);
            var qTokens = qNorm.Split(new[] { ' ', '-', '_', '(', ')' }, StringSplitOptions.RemoveEmptyEntries)
                               .Where(t => t.Length >= 3)
                               .ToList();

            NavWaypoint best = null;
            int bestScore = 0;
            var shipOrigin = grid?.WorldMatrix.Translation ?? VRageMath.Vector3D.Zero;

            foreach (var w in waypoints)
            {
                string wNorm = NormalizeForMatch($"{w.Name} {w.GridName}");
                int score = 0;

                if (NormalizeForMatch(w.Name) == qNorm) score += 180;
                else if (wNorm.Contains(qNorm)) score += 100;

                foreach (var tok in qTokens)
                {
                    if (wNorm.Contains(tok)) score += 45;
                    else if (Levenshtein(tok, NormalizeForMatch(w.Name)) <= 2) score += 25;
                }

                if (score == 0) continue; // Nunca elegir un punto cuyo nombre no tenga relación

                // Priorizar fuertemente objetivos cercanos si empatan en nombre
                double dist = VRageMath.Vector3D.Distance(shipOrigin, w.Coords);
                if (dist < 1000.0) score += 120;
                else if (dist < 3000.0) score += 50;

                string rel = w.Relation ?? "Unknown";
                if (rel == "Ally") score += 25;
                else if (rel == "Neutral") score += 10;
                else if (rel == "Enemy") score -= 60;

                if (score > bestScore)
                {
                    bestScore = score;
                    best = w;
                }
            }

            if (best != null)
                Dbg($"[NAV] waypoint '{best.Name}' ({best.Type}, dist={VRageMath.Vector3D.Distance(shipOrigin, best.Coords):0}m, score={bestScore})");

            return bestScore >= 60 ? best : null;
        }
    }
}
