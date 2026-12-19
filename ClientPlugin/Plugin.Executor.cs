
using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities;
using Sandbox.ModAPI.Ingame;

namespace ClientPlugin
{
    public partial class Plugin
    {
        private readonly List<string> _pendingLocalNotes = new();

        private List<string> ExecutePlan(string json, MyCubeGrid grid, out bool sentToPb)
        {
            sentToPb = false;
            var localFeedback = new List<string>();
            var commands = new List<string>();
            var actions = ParseMultipleJsons(json);

            if (actions.Count == 0)
            {
                localFeedback.Add("ERR|No pude interpretar esa orden");
                return localFeedback;
            }

            foreach (var a in actions)
            {
                var act = GetAction(a);
                if (act == null) continue;

                switch (act)
                {
                    case "NONE":
                        localFeedback.Add("NONE|Sistemas en línea, capitán. ¿En qué puedo ayudarle?");
                        break;

                    case "ANSWER":
                    {
                        var text = Extract(a, "text");
                        if (!string.IsNullOrEmpty(text) && text != "0")
                            localFeedback.Add("OK|" + text);
                        break;
                    }

                    case "INVOKE":
                    {
                        var blockName = Extract(a, "block");
                        var method = Extract(a, "method");
                        bool isGroup = GetGridGroups(grid).Any(g => g != null && g.Name.Equals(blockName, StringComparison.OrdinalIgnoreCase));

                        if (!isGroup)
                        {
                            var block = FindBlockInGrid(grid, blockName);
                            if (block == null) { localFeedback.Add($"ERR|Bloque o grupo '{blockName}' no encontrado"); break; }
                            if (!ValidateInvoke(grid, blockName, method, out var err)) { localFeedback.Add($"ERR|{err}"); break; }
                        }
                        commands.Add($"INVOKE|{blockName}|{method}");
                        break;
                    }

                    case "SET_PROPERTY":
                    {
                        var blockName = Extract(a, "block");
                        var prop = NormalizePropertyName(Extract(a, "property"));
                        var type = Extract(a, "type");
                        var value = Extract(a, "value");

                        if (string.IsNullOrEmpty(type) || type == "0")
                            type = InferPropertyType(prop, value);

                        if (type == "color" || prop == "Color") value = NormalizeColorValue(value);
                        else if (type == "float") value = ClampPropertyValue(prop, value);

                        commands.Add($"SET_PROP|{blockName}|{prop}|{type}|{value}");
                        break;
                    }

                    case "GET_PROPERTY":
                    {
                        var blockName = Extract(a, "block");
                        var prop = NormalizePropertyName(Extract(a, "property"));
                        commands.Add($"GET_PROP|{blockName}|{prop}");
                        break;
                    }

                    case "LIST_PROPERTIES":
                    {
                        var blockName = Extract(a, "block");
                        commands.Add($"LIST_PROPS|{blockName}");
                        break;
                    }

                    case "THRUST":
                    {
                        var axis = Extract(a, "axis");
                        var value = ClampPropertyValue("ThrustOverridePercentage", Extract(a, "value"));
                        commands.Add($"THRUST|{axis}|{value}");
                        break;
                    }

                    case "GYRO":
                    {
                        var p = Extract(a, "pitch");
                        var y = Extract(a, "yaw");
                        var r = Extract(a, "roll");
                        commands.Add($"GYRO|{p}|{y}|{r}");
                        break;
                    }

                    case "STOP":
                        commands.Add("STOP");
                        break;

                    case "LIGHTS":
                    {
                        var on = a.Contains("true") ? "true" : "false";
                        commands.Add($"LIGHTS|{on}");
                        break;
                    }

                    case "QUERY":
                    {
                        var text = Extract(a, "text");
                        localFeedback.Add("OK|" + AnswerQuery(text, grid));
                        break;
                    }

                    case "LIST_BLOCKS":
                        ShowBlockList(grid.DisplayName);
                        break;

                    default:
                        localFeedback.Add($"ERR|Acción desconocida: {act}");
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
                }
                else
                {
                    localFeedback.Add("ERR|No se pudo contactar con el bloque [AI_CTRL]");
                }
            }

            return localFeedback;
        }

        private static string InferPropertyType(string prop, string value)
        {
            if (prop == "Color") return "color";
            if (prop == "Name") return "string";
            if (prop == "ChargeMode") return "enum";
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

                var entries = pbData.Substring(4).Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
                var combined = new List<string>(_pendingLocalNotes);
                _pendingLocalNotes.Clear();
                combined.AddRange(entries);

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

                if (status == "NONE")
                {
                    ShowChat(detail);
                    return;
                }
                if (status == "OK") oks.Add(detail);
                else if (status == "ERR") errs.Add(detail);
            }

            if (oks.Count > 0 && errs.Count == 0)
            {
                ShowChat($"Afirmativo, capitán: {string.Join(". ", oks)}.");
            }
            else if (oks.Count > 0 && errs.Count > 0)
            {
                ShowChat($"Parcialmente completado, capitán: {string.Join(". ", oks)}. Falló: {string.Join(". ", errs)}.");
            }
            else if (errs.Count > 0)
            {
                ShowChat($"Negativo, capitán: {string.Join(". ", errs)}.");
            }
        }

        private string AnswerQuery(string question, MyCubeGrid grid)
        {
            var lower = (question ?? "").ToLowerInvariant();
            if (lower.Contains("batería") || lower.Contains("bateria") || lower.Contains("battery"))
            {
                foreach (var b in grid.GetFatBlocks<MyCubeBlock>())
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
                foreach (var b in grid.GetFatBlocks<MyCubeBlock>())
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
                foreach (var b in grid.GetFatBlocks<MyCubeBlock>())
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

        private MyCubeBlock FindBlockInGrid(MyCubeGrid grid, string name)
        {
            foreach (var b in grid.GetFatBlocks<MyCubeBlock>())
            {
                var tb = b as IMyTerminalBlock;
                if (tb != null && (tb.CustomName ?? "").Equals(name, StringComparison.OrdinalIgnoreCase))
                    return b;
            }
            foreach (var b in grid.GetFatBlocks<MyCubeBlock>())
            {
                string subtype = "";
                try { subtype = b.BlockDefinition.Id.SubtypeName ?? ""; } catch { }
                if (subtype.Equals(name, StringComparison.OrdinalIgnoreCase))
                    return b;
            }
            foreach (var b in grid.GetFatBlocks<MyCubeBlock>())
            {
                var tb = b as IMyTerminalBlock;
                if (tb != null && (tb.CustomName ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
                    return b;
            }
            return null;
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
            var block = FindBlockInGrid(grid, blockName);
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
                foreach (var b in grid.GetFatBlocks<MyCubeBlock>())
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
    }
}
