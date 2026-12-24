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
                return new List<string> { "ERR|No pude interpretar esa orden" };
            }

            // Si contiene SAVE_SEQUENCE, guardar en disco y confirmar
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
                        return new List<string> { $"OK|Secuencia '{seqName}' guardada en memoria permanente" };
                    }
                }
            }

            // Detectar si es una secuencia multi-paso con WAIT o repeat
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

                ProcessActiveSequences();
                string repNote = repeatCount > 1 ? $" ({repeatCount} ciclos)" : "";
                return new List<string> { $"OK|Secuencia dinámica iniciada ({cleanSteps.Count} pasos{repNote})" };
            }

            return ExecuteSinglePlanStep(json, grid, out sentToPb);
        }

        private List<string> ExecuteSinglePlanStep(string json, MyCubeGrid grid, out bool sentToPb)
        {
            sentToPb = false;
            var localFeedback = new List<string>();
            var commands = new List<string>();
            var actions = ParseMultipleJsons(json);
            bool listedBlocks = false;
            bool invokedGroup = false;

            if (actions.Count == 0)
            {
                _ordersWithNoAction++;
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

                    if (!anySupports)
                    {
                        Dbg($"Ignorado '{method}' en grupo '{target.resolvedName}': ningún bloque soporta esa interfaz.");
                        return;
                    }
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

                var delayStr = Extract(a, "delay");
                if (float.TryParse(delayStr, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float delaySec) && delaySec > 0.05f)
                {
                    if (delaySec > 60f) delaySec = 60f;
                    string strippedJson = System.Text.RegularExpressions.Regex.Replace(
                        a, ",?\\s*\"delay\"\\s*:\\s*[0-9.]+", "");

                    _scheduledActions.Add(new ScheduledAction
                    {
                        ExecuteAtUtc = DateTime.UtcNow.AddSeconds(delaySec),
                        ActionJson = strippedJson,
                        TargetGrid = grid.DisplayName,
                        Description = act
                    });
                    Dbg($"[schedule] Programado '{act}' en +{delaySec:0.#}s");
                    continue;
                }

                switch (act)
                {
                    case "NONE":
                        localFeedback.Add("NONE|Sistemas en línea, capitán. ¿En qué puedo ayudarle?");
                        break;

                    case "CHAT":
                    {
                        string orderSnapshot = _lastOrderText;
                        string shipSnapshot = BuildTacticalTelemetry(grid);
                        Task.Run(() =>
                        {
                            string reply = ChatWithAi(orderSnapshot, shipSnapshot);
                            _outputQueue.Enqueue((reply, null));
                        });
                        break;
                    }

                    case "SEQUENCE":
                    {
                        var seq = RemoveAccents((Extract(a, "name") ?? "").ToLowerInvariant());
                        ScheduleNamedSequence(grid, seq, commands, localFeedback);
                        break;
                    }

                    case "SAY":
                    case "ANSWER":
                    {
                        var text = Extract(a, "text");
                        if (!string.IsNullOrEmpty(text) && text != "0")
                            localFeedback.Add("SAY|" + text);
                        break;
                    }

                    case "DO":
                    case "INVOKE":
                    {
                        var method = Extract(a, "cmd");
                        if (string.IsNullOrEmpty(method) || method == "0")
                            method = Extract(a, "method");

                        foreach (var target in GetTargetBlocks(a))
                            HandleBlockCommand(target, method);
                        break;
                    }

                    case "SET":
                    case "SET_PROPERTY":
                    {
                        var rawProp = Extract(a, "prop");
                        if (string.IsNullOrEmpty(rawProp) || rawProp == "0")
                            rawProp = Extract(a, "property");
                        var prop = NormalizePropertyName(rawProp);

                        var value = Extract(a, "val");
                        if (string.IsNullOrEmpty(value))
                            value = Extract(a, "value");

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
                        break;
                    }

                    case "NAVIGATE":
                    {
                        var destName = Extract(a, "name");
                        if (string.IsNullOrEmpty(destName) || destName == "0") destName = "Destino";
                        var xStr = Extract(a, "x");
                        var yStr = Extract(a, "y");
                        var zStr = Extract(a, "z");
                        var speedStr = Extract(a, "speed");
                        if (string.IsNullOrEmpty(speedStr) || speedStr == "0") speedStr = "100";

                        var distStr = Extract(a, "distance");
                        double standoff = 0.0;
                        bool hasCustomDist = double.TryParse(distStr, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out double parsedDist) && parsedDist > 0;

                        if (hasCustomDist)
                        {
                            standoff = parsedDist;
                        }
                        else
                        {
                            string ordLower = RemoveAccents((_lastOrderText ?? "").ToLowerInvariant());
                            if (!ordLower.Contains("gps"))
                                standoff = 150.0;
                        }

                        if (!string.IsNullOrEmpty(_lastOrderText))
                        {
                            var gpsMatch = System.Text.RegularExpressions.Regex.Match(
                                _lastOrderText, @"GPS:([^:]+):([-\d.]+):([-\d.]+):([-\d.]+):");
                            if (gpsMatch.Success)
                            {
                                destName = gpsMatch.Groups[1].Value.Trim();
                                xStr = gpsMatch.Groups[2].Value;
                                yStr = gpsMatch.Groups[3].Value;
                                zStr = gpsMatch.Groups[4].Value;
                                if (!hasCustomDist) standoff = 0.0;
                            }
                        }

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
                            if (string.IsNullOrEmpty(altStr) || altStr == "0") altStr = "500";

                            string safeName = destName.Replace("|", " ").Replace(";", " ");
                            string fx = targetPos.X.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                            string fy = targetPos.Y.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                            string fz = targetPos.Z.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                            _currentAutoMode = "NAVIGATE";
                            AddUniqueCommand($"NAVIGATE|{safeName}|{fx}|{fy}|{fz}|{speedStr}|{standoff:0}|{altStr}");
                        }
                        else
                        {
                            localFeedback.Add($"ERR|No encontré coordenadas válidas para '{destName}'. Verifica tus marcadores GPS, balizas o antenas.");
                        }
                        break;
                    }

                    case "SET_NAV":
                    {
                        var speedStr = Extract(a, "speed");
                        if (string.IsNullOrEmpty(speedStr) || speedStr == "0") speedStr = "-1";
                        var altStr = Extract(a, "altitude");
                        if (string.IsNullOrEmpty(altStr) || altStr == "0") altStr = "-1";
                        AddUniqueCommand($"SET_NAV|{speedStr}|{altStr}");
                        break;
                    }

                    case "LEVEL":
                        _currentAutoMode = "LEVEL";
                        AddUniqueCommand("LEVEL");
                        break;

                    case "LAND":
                        _currentAutoMode = "LAND";
                        AddUniqueCommand("LAND");
                        break;

                    case "DOCK":
                    {
                        var targetQuery = Extract(a, "target");
                        if (string.IsNullOrEmpty(targetQuery) || targetQuery == "0")
                            targetQuery = Extract(a, "name");

                        var connInfo = FindNearestDockableConnector(grid, targetQuery);
                        if (connInfo == null)
                        {
                            localFeedback.Add($"ERR|No encontré ningún conector libre compatible con la orientación de tu nave{(string.IsNullOrEmpty(targetQuery) || targetQuery == "0" ? "" : $" en '{targetQuery}'")}.");
                        }
                        else
                        {
                            var (cName, tGridId, pos, fwd, up) = connInfo.Value;
                            var inv = System.Globalization.CultureInfo.InvariantCulture;
                            string safeName = cName.Replace("|", " ").Replace(";", " ");
                            _currentAutoMode = "DOCK";
                            AddUniqueCommand(
                                $"DOCK|{safeName}|" +
                                $"{pos.X.ToString("0.###", inv)}|{pos.Y.ToString("0.###", inv)}|{pos.Z.ToString("0.###", inv)}|" +
                                $"{fwd.X.ToString("0.###", inv)}|{fwd.Y.ToString("0.###", inv)}|{fwd.Z.ToString("0.###", inv)}|" +
                                $"{up.X.ToString("0.###", inv)}|{up.Y.ToString("0.###", inv)}|{up.Z.ToString("0.###", inv)}|{tGridId}");
                        }
                        break;
                    }

                    case "MOVE_REL":
                    {
                        var axis = Extract(a, "axis");
                        var metersStr = Extract(a, "meters");
                        if (string.IsNullOrEmpty(metersStr) || metersStr == "0")
                            metersStr = Extract(a, "distance");
                        if (string.IsNullOrEmpty(metersStr) || metersStr == "0")
                            metersStr = "20";
                        _currentAutoMode = "MOVE_REL";
                        AddUniqueCommand($"MOVE_REL|{axis}|{metersStr}");
                        break;
                    }

                    case "PRODUCE":
                    {
                        var resolved = ResolveTarget(Extract(a, "block"));
                        var blockName = string.IsNullOrEmpty(resolved.resolvedName) || resolved.resolvedName == "0" ? "auto" : resolved.resolvedName;
                        var rawItem = Extract(a, "item");
                        var countStr = Extract(a, "count");

                        if (countStr == "0")
                        {
                            AddUniqueCommand($"CLEAR_QUEUE|{blockName}|ALL");
                            break;
                        }
                        if (string.IsNullOrEmpty(countStr)) countStr = "1";

                        var (exactBp, suggestions) = FindBestBlueprintCandidates(rawItem);
                        if (!string.IsNullOrEmpty(exactBp))
                        {
                            LearnBlueprintMapping(_lastOrderText, exactBp);
                            AddUniqueCommand($"PRODUCE|{blockName}|{exactBp}|{countStr}");
                        }
                        else if (suggestions.Count > 0)
                        {
                            var options = string.Join(", ", suggestions.Select((s, idx) => $"{idx + 1}) {s.displayName} [{s.subtypeId}]"));
                            localFeedback.Add($"SAY|No encontré exactamente '{rawItem}', capitán. Los más parecidos disponibles son: {options}. ¿Cuál desea que fabrique?");
                        }
                        else
                        {
                            localFeedback.Add($"ERR|No encontré ningún plano de fabricación parecido a '{rawItem}' en la base de datos del juego");
                        }
                        break;
                    }

                    case "DISASSEMBLE":
                    {
                        var resolved = ResolveTarget(Extract(a, "block"));
                        var blockName = string.IsNullOrEmpty(resolved.resolvedName) || resolved.resolvedName == "0" ? "auto" : resolved.resolvedName;
                        var rawItem = Extract(a, "item");
                        var countStr = Extract(a, "count");
                        if (string.IsNullOrEmpty(countStr) || countStr == "0") countStr = "1";

                        AddUniqueCommand($"DISASSEMBLE|{blockName}|{ResolveBlueprintSubtype(rawItem)}|{countStr}");
                        break;
                    }

                    case "CLEAR_QUEUE":
                    {
                        var resolved = ResolveTarget(Extract(a, "block"));
                        var blockName = string.IsNullOrEmpty(resolved.resolvedName) || resolved.resolvedName == "0" ? "auto" : resolved.resolvedName;
                        var rawItem = Extract(a, "item");
                        string itemSub = (string.IsNullOrEmpty(rawItem) || rawItem == "0" || rawItem.Equals("ALL", StringComparison.OrdinalIgnoreCase))
                            ? "ALL"
                            : ResolveBlueprintSubtype(rawItem);

                        AddUniqueCommand($"CLEAR_QUEUE|{blockName}|{itemSub}");
                        break;
                    }

                    case "MOVE_ITEMS":
                    {
                        var src = ResolveTarget(Extract(a, "from"));
                        var dst = ResolveTarget(Extract(a, "to"));
                        var srcBlock = string.IsNullOrEmpty(src.resolvedName) || src.resolvedName == "0" ? "auto" : src.resolvedName;
                        var dstBlock = string.IsNullOrEmpty(dst.resolvedName) || dst.resolvedName == "0" ? "auto" : dst.resolvedName;
                        var rawItem = Extract(a, "item");
                        var countStr = Extract(a, "count");
                        if (string.IsNullOrEmpty(countStr)) countStr = "0";

                        AddUniqueCommand($"MOVE|{srcBlock}|{dstBlock}|{ResolveItemSubtype(rawItem)}|{countStr}");
                        break;
                    }

                    case "DEPOSIT_ALL":
                    {
                        var dst = ResolveTarget(Extract(a, "to"));
                        var dstBlock = string.IsNullOrEmpty(dst.resolvedName) || dst.resolvedName == "0" ? "auto" : dst.resolvedName;
                        localFeedback.Add(DepositAllPlayerItems(grid, dstBlock));
                        break;
                    }

                    case "TAKE_ITEMS":
                    {
                        var rawItem = Extract(a, "item");
                        var countStr = Extract(a, "count");
                        float count = 10f;
                        float.TryParse(countStr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out count);
                        if (count <= 0f) count = 10f;

                        localFeedback.Add(GiveItemsToPlayer(grid, ResolveItemSubtype(rawItem), count));
                        break;
                    }

                    case "POWER_PROFILE":
                    {
                        var mode = (Extract(a, "mode") ?? "").ToLowerInvariant();
                        ApplyPowerProfile(grid, mode, commands, localFeedback);
                        break;
                    }

                    case "LIST_BLOCKS":
                        if (!listedBlocks) { listedBlocks = true; ShowBlockList(grid.DisplayName); }
                        break;

                    case "GET_PROPERTY":
                    {
                        var target = ResolveTarget(Extract(a, "block"));
                        var prop = NormalizePropertyName(Extract(a, "property"));
                        if (target.entityId.HasValue)
                            AddUniqueCommand($"GET_PROP_ID|{target.entityId.Value}|{prop}");
                        else
                            AddUniqueCommand($"GET_PROP|{target.resolvedName}|{prop}");
                        break;
                    }

                    case "LIST_PROPERTIES":
                    {
                        if (commands.Any(c => c.StartsWith("LIST_PROPS"))) break;
                        var target = ResolveTarget(Extract(a, "block"));
                        if (target.entityId.HasValue)
                            AddUniqueCommand($"LIST_PROPS_ID|{target.entityId.Value}");
                        else
                            AddUniqueCommand($"LIST_PROPS|{target.resolvedName}");
                        break;
                    }

                    case "THRUST":
                    {
                        var axis = Extract(a, "axis");
                        var value = ClampPropertyValue("ThrustOverridePercentage", Extract(a, "value"));
                        if (_currentAutoMode != "NAVIGATE")
                            _currentAutoMode = "NONE";
                        AddUniqueCommand($"THRUST|{axis}|{value}");
                        break;
                    }

                    case "GYRO":
                    {
                        var p = Extract(a, "pitch");
                        var y = Extract(a, "yaw");
                        var r = Extract(a, "roll");
                        AddUniqueCommand($"GYRO|{p}|{y}|{r}");
                        break;
                    }

                    case "STOP":
                        _currentAutoMode = "NONE";
                        AddUniqueCommand("STOP");
                        _activeSequences.Clear();
                        break;

                    case "LIGHTS":
                    {
                        var onVal = Extract(a, "on");
                        var on = onVal.Equals("true", StringComparison.OrdinalIgnoreCase) ? "true" : "false";
                        AddUniqueCommand($"LIGHTS|{on}");
                        break;
                    }

                    case "QUERY":
                    {
                        var text = Extract(a, "text");
                        localFeedback.Add("OK|" + AnswerQuery(text, grid));
                        break;
                    }

                    case "ALERTS":
                    {
                        var enabledVal = Extract(a, "enabled");
                        bool enable = enabledVal.Equals("true", StringComparison.OrdinalIgnoreCase);
                        _alertsEnabled = enable;
                        if (!enable) _alertCooldowns.Clear();
                        localFeedback.Add(enable
                            ? "OK|Sistema de alertas proactivas activado"
                            : "OK|Sistema de alertas proactivas desactivado");
                        break;
                    }

                    case "REPORT_STATUS":
                        localFeedback.Add("OK|" + BuildFullShipReport(grid));
                        break;

                    case "REPORT_DAMAGE":
                        localFeedback.Add("OK|" + BuildDamageReport(grid));
                        break;

                    default:
                    {
                        string normalizedAct = act.Replace("_", "");
                        var matchedMethod = MethodCatalog.Keys
                            .FirstOrDefault(m => m.Equals(normalizedAct, StringComparison.OrdinalIgnoreCase));

                        if (matchedMethod != null)
                        {
                            var target = ResolveTarget(Extract(a, "block"));
                            HandleBlockCommand(target, matchedMethod);
                            break;
                        }

                        localFeedback.Add($"ERR|Acción desconocida: {act}");
                        _ordersWithUnknownAction++;
                        break;
                    }
                }
            }

            if (localFeedback.Count > 0 && localFeedback.All(f => f.StartsWith("NONE|")))
                _ordersWithNoAction++;

            if (localFeedback.Any(f => f.StartsWith("ERR|")))
                _ordersWithExecutionError++;

            if (commands.Count > 0)
            {
                sentToPb = SendBatchToPb(commands, grid.DisplayName);
                if (sentToPb)
                {
                    _pendingLocalNotes.Clear();
                    _pendingLocalNotes.AddRange(localFeedback);
                }
                else
                {
                    localFeedback.Add("ERR|No se pudo contactar con el bloque [AI_CTRL]");
                    _ordersWithExecutionError++;
                }
            }

            return localFeedback;
        }

        private void ScheduleNamedSequence(MyCubeGrid grid, string seqName, List<string> immediateCmds, List<string> localFeedback)
        {
            var blocks = GetConstructBlocks(grid).ToList();

            void DeferCommand(float seconds, string jsonCmd)
            {
                _scheduledActions.Add(new ScheduledAction
                {
                    ExecuteAtUtc = DateTime.UtcNow.AddSeconds(seconds),
                    ActionJson = jsonCmd,
                    TargetGrid = grid.DisplayName,
                    Description = seqName
                });
            }

            if (seqName.Contains("despeg") || seqName.Contains("takeoff") || seqName.Contains("launch"))
            {
                foreach (var b in blocks)
                {
                    var tb = b as IMyTerminalBlock;
                    if (tb == null || IsProtectedPb(b)) continue;
                    if (b is IMyGasTank)
                        immediateCmds.Add($"SET_PROP_ID|{b.EntityId}|Stockpile|bool|false");
                    else if (b is IMyThrust || b is IMyReactor || b is IMyGyro)
                        immediateCmds.Add($"INVOKE_ID|{b.EntityId}|TurnOn");
                }
                foreach (var b in blocks)
                {
                    if (b is IMyShipConnector)
                        DeferCommand(1.5f, $"{{\"action\":\"DO\",\"blocks\":[\"{b.EntityId}\"],\"cmd\":\"Disconnect\"}}");
                    else if (b is IMyLandingGear)
                        DeferCommand(1.5f, $"{{\"action\":\"DO\",\"blocks\":[\"{b.EntityId}\"],\"cmd\":\"Unlock\"}}");
                }
                DeferCommand(2.5f, "{\"action\":\"THRUST\",\"axis\":\"up\",\"value\":0.4}");
                DeferCommand(4.5f, "{\"action\":\"STOP\"}");
                localFeedback.Add("OK|Secuencia de despegue iniciada (combustible -> desacoplar -> elevación)");
            }
            else if (seqName.Contains("aterriz") || seqName.Contains("land") || seqName.Contains("dock"))
            {
                foreach (var b in blocks)
                {
                    if (b is IMyLandingGear)
                        immediateCmds.Add($"SET_PROP_ID|{b.EntityId}|AutoLock|bool|true");
                    else if (b is IMyShipConnector)
                        immediateCmds.Add($"INVOKE_ID|{b.EntityId}|TurnOn");
                }
                foreach (var b in blocks)
                {
                    if (b is IMyLandingGear)
                        DeferCommand(1.5f, $"{{\"action\":\"DO\",\"blocks\":[\"{b.EntityId}\"],\"cmd\":\"Lock\"}}");
                    else if (b is IMyShipConnector)
                        DeferCommand(1.5f, $"{{\"action\":\"DO\",\"blocks\":[\"{b.EntityId}\"],\"cmd\":\"Connect\"}}");
                }
                foreach (var b in blocks)
                {
                    if (b is IMyGasTank)
                        DeferCommand(3.0f, $"{{\"action\":\"SET\",\"blocks\":[\"{b.EntityId}\"],\"prop\":\"Stockpile\",\"val\":\"true\"}}");
                }
                DeferCommand(3.0f, "{\"action\":\"STOP\"}");
                localFeedback.Add("OK|Secuencia de aterrizaje/acoplamiento ejecutada");
            }
            else if (seqName.Contains("abrir") && seqName.Contains("hangar"))
            {
                foreach (var b in blocks)
                {
                    if (b is IMyAirVent)
                        immediateCmds.Add($"SET_PROP_ID|{b.EntityId}|Depressurize|bool|true");
                    else if (b is IMyLightingBlock)
                        immediateCmds.Add($"SET_PROP_ID|{b.EntityId}|Color|color|1,0.5,0");
                }
                foreach (var b in blocks)
                {
                    if (b is IMyDoor)
                        DeferCommand(4.0f, $"{{\"action\":\"DO\",\"blocks\":[\"{b.EntityId}\"],\"cmd\":\"OpenDoor\"}}");
                }
                localFeedback.Add("OK|Despresurizando hangar; las compuertas se abrirán en 4 segundos");
            }
            else if (seqName.Contains("cerrar") && seqName.Contains("hangar"))
            {
                foreach (var b in blocks)
                {
                    if (b is IMyDoor)
                        immediateCmds.Add($"INVOKE_ID|{b.EntityId}|CloseDoor");
                }
                foreach (var b in blocks)
                {
                    if (b is IMyAirVent)
                        DeferCommand(5.0f, $"{{\"action\":\"SET\",\"blocks\":[\"{b.EntityId}\"],\"prop\":\"Depressurize\",\"val\":\"false\"}}");
                    else if (b is IMyLightingBlock)
                        DeferCommand(5.0f, $"{{\"action\":\"SET\",\"blocks\":[\"{b.EntityId}\"],\"prop\":\"Color\",\"val\":\"1,1,1\"}}");
                }
                localFeedback.Add("OK|Cerrando compuertas; el hangar se presurizará en 5 segundos");
            }
            else
            {
                localFeedback.Add($"ERR|Secuencia '{seqName}' desconocida (disponibles: despegue, aterrizaje, abrir_hangar, cerrar_hangar)");
            }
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

                if (movedStacks > 0)
                    return $"OK|Guardados {movedStacks}/{eligibleStacks} lotes de materiales en los contenedores de la nave";

                if (!anySpaceAvailable)
                    return "ERR|Todos los contenedores de la nave están llenos";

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

        private bool SendBatchToPb(List<string> commands, string targetGrid)
        {
            if (commands == null || commands.Count == 0) return false;
            try
            {
                var (pb, grid) = FindTarget(targetGrid);
                if (pb == null || grid == null || !IsInSuitRange(grid)) return false;

                if (commands.Count > MaxBatchSize)
                    commands = commands.Take(MaxBatchSize).ToList();

                var batched = string.Join(";", commands);
                pb.CustomData = batched;
                _lastPb = pb;
                _lastSentPayload = batched;
                _lastSentGrid = grid.DisplayName;
                Dbg($"Enviado ({commands.Count}) a '{grid.DisplayName}': {batched}");
                return true;
            }
            catch (Exception ex) { Dbg("ERROR SendBatchToPb: " + ex); return false; }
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

                if (pbData.Contains("detenida") || pbData.Contains("completado") ||
                    pbData.Contains("alcanzado") || pbData.Contains("anclados") ||
                    pbData.Contains("nivelada") || pbData.Contains("abortado"))
                {
                    _currentAutoMode = "NONE";
                }

                var entries = pbData.Substring(4).Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
                var combined = new List<string>(_pendingLocalNotes);
                _pendingLocalNotes.Clear();
                combined.AddRange(entries);

                if (_lastPb?.CubeGrid != null && !string.IsNullOrEmpty(_lastOrderText))
                {
                    RecordChatTurn(_lastPb.CubeGrid.EntityId, _lastOrderText,
                        $"{_lastPlanJson} -> {string.Join(" | ", entries)}");
                }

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

        private string AnswerQuery(string question, MyCubeGrid grid)
        {
            var lower = (question ?? "").ToLowerInvariant();
            if (lower.Contains("batería") || lower.Contains("bateria") || lower.Contains("battery"))
            {
                foreach (var b in GetConstructBlocks(grid))
                {
                    if (b is IMyBatteryBlock batt)
                    {
                        var tb = b as IMyTerminalBlock;
                        return $"{tb?.CustomName}: {batt.CurrentStoredPower:0.0} / {batt.MaxStoredPower:0.0} MWh";
                    }
                }
            }
            if (lower.Contains("luz") || lower.Contains("light"))
            {
                int on = 0, total = 0;
                foreach (var b in GetConstructBlocks(grid))
                {
                    if (b is IMyLightingBlock light)
                    {
                        total++;
                        if (light.Enabled) on++;
                    }
                }
                return $"Luces: {on}/{total} encendidas";
            }
            if (lower.Contains("propulsor") || lower.Contains("thruster"))
            {
                int on = 0, total = 0;
                foreach (var b in GetConstructBlocks(grid))
                {
                    if (b is IMyThrust t)
                    {
                        total++;
                        if (t.ThrustOverridePercentage > 0) on++;
                    }
                }
                return $"Propulsores: {on}/{total} con empuje";
            }
            return "No tengo información sobre eso";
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
            FindNearestDockableConnector(MyCubeGrid myGrid, string query, double maxRange = 2500.0)
        {
            var myPos = myGrid.WorldMatrix.Translation;
            string q = NormalizeForMatch(query ?? "");
            if (q == "0" || q == "auto") q = "";

            var myBlocks = GetConstructBlocks(myGrid).ToList();
            var myConn = myBlocks.OfType<IMyShipConnector>().FirstOrDefault(c => c.IsFunctional);
            var myCockpit = myBlocks.OfType<IMyShipController>().FirstOrDefault(c => c.CanControlShip);

            var gravVec = Sandbox.Game.GameSystems.MyGravityProviderSystem.CalculateNaturalGravityInPoint(myPos);
            bool inGravity = gravVec.LengthSquared() > 0.01;
            var planetUp = inGravity ? -VRageMath.Vector3D.Normalize(gravVec) : VRageMath.Vector3D.Up;

            double myConnVerticalComp = 0.0;
            if (myConn != null && myCockpit != null)
            {
                var localFwd = VRageMath.Vector3D.TransformNormal(
                    myConn.WorldMatrix.Forward, VRageMath.MatrixD.Transpose(myCockpit.WorldMatrix));
                myConnVerticalComp = localFwd.Y;
            }
            else if (myConn != null && inGravity)
            {
                myConnVerticalComp = VRageMath.Vector3D.Dot(myConn.WorldMatrix.Forward, planetUp);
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

                    if (inGravity && myConn != null)
                    {
                        double targetUpDot = VRageMath.Vector3D.Dot(conn.WorldMatrix.Forward, planetUp);
                        if (Math.Abs(myConnVerticalComp + targetUpDot) > 0.38)
                            continue;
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

            if (candidates.Count == 0) return null;
            var best = candidates.OrderBy(c => c.dist).First();
            return (best.name, best.gridId, best.pos, best.fwd, best.up);
        }
    }
}
