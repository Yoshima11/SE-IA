using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Sandbox.Game.Entities;
using Sandbox.ModAPI.Ingame;

namespace ClientPlugin
{
    public partial class Plugin
    {
        private void SendToPb(string json, string targetGrid)
        {
            try
            {
                var jsons = ParseMultipleJsons(json);
                if (jsons.Count == 0) { Dbg("Sin JSON: " + json); ShowChat("No entendí: " + json); return; }

                var simpleCommands = new List<string>();
                foreach (var j in jsons)
                {
                    var simple = JsonToSimple(j);
                    if (simple == null) { Dbg("JSON no reconocido: " + j); continue; }
                    if (simple == "NONE") continue;
                    simpleCommands.Add(simple);
                }
                if (simpleCommands.Count == 0) { Dbg("Solo NONE"); return; }

                if (simpleCommands.Contains("LIST_BLOCKS"))
                {
                    ShowBlockList(targetGrid);
                    simpleCommands.RemoveAll(c => c == "LIST_BLOCKS");
                    if (simpleCommands.Count == 0) return;
                }

                var firstKey = GetBatchKey(simpleCommands[0]);
                foreach (var cmd in simpleCommands)
                {
                    if (GetBatchKey(cmd) != firstKey)
                    {
                        Dbg($"Comando compuesto rechazado: {string.Join(" | ", simpleCommands)}");
                        ShowChat("Comando compuesto. Envía las órdenes por separado.");
                        return;
                    }
                }

                var (pb, grid) = FindTarget(targetGrid);
                if (pb == null) { Dbg($"PB no encontrado (grid='{targetGrid ?? "(auto)"}')"); return; }
                if (grid == null) { Dbg("Sin grid"); return; }
                if (!IsInSuitRange(grid)) return;

                var deduped = new List<string>();
                var seen = new HashSet<string>();
                foreach (var cmd in simpleCommands)
                {
                    string resolved = ResolveBlockReference(grid, cmd);
                    if (!seen.Add(resolved)) continue;
                    if (!ValidateBlockAction(grid, resolved, out var error))
                    {
                        Dbg($"Rechazado: {error}");
                        ShowChat(error);
                        continue;
                    }
                    deduped.Add(resolved);
                }
                if (deduped.Count == 0) return;

                if (deduped.Count > MaxBatchSize)
                {
                    Dbg($"Lote truncado: {deduped.Count} -> {MaxBatchSize}");
                    deduped = deduped.Take(MaxBatchSize).ToList();
                }

                var batched = string.Join(";", deduped);

                if (batched == _lastSentPayload && grid.DisplayName == _lastSentGrid)
                {
                    Dbg($"Ignorado por duplicado: {batched}");
                    return;
                }

                pb.CustomData = batched;
                _lastPb = pb;
                _lastSentPayload = batched;
                _lastSentGrid = grid.DisplayName;
                Dbg($"Enviado ({deduped.Count}) a '{grid.DisplayName}': {batched}");
                ShowChat(deduped.Count == 1 ? batched : $"Enviado {deduped.Count} comandos");
            }
            catch (Exception ex) { Dbg("ERROR SendToPb: " + ex); }
        }

        private string ResolveBlockReference(MyCubeGrid grid, string simple)
        {
            if (grid == null) return simple;
            var parts = simple.Split('|');
            if (parts.Length < 2) return simple;

            string action = parts[0];
            if (action != "INVOKE" && action != "ACTIVATE" && action != "SET_PROP" &&
                action != "GET_PROP" && action != "LIST_PROPS")
                return simple;

            string blockName = parts[1];
            var block = FindBlockInGrid(grid, blockName);
            if (block == null) return simple;

            var tb = block as Sandbox.ModAPI.Ingame.IMyTerminalBlock;
            if (tb != null && !string.IsNullOrEmpty(tb.CustomName))
            {
                parts[1] = tb.CustomName;
                return string.Join("|", parts);
            }
            return simple;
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
                    var tb = b as Sandbox.ModAPI.Ingame.IMyTerminalBlock;
                    if (tb == null) continue;
                    string subtype = "?";
                    try { subtype = b.BlockDefinition.Id.SubtypeName ?? "?"; } catch { }
                    string name = string.IsNullOrEmpty(tb.CustomName) ? subtype : tb.CustomName;
                    bool? enabled = null;
                    var func = b as Sandbox.ModAPI.Ingame.IMyFunctionalBlock;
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

        private MyCubeBlock FindBlockInGrid(MyCubeGrid grid, string name)
        {
            foreach (var b in grid.GetFatBlocks<MyCubeBlock>())
            {
                var tb = b as Sandbox.ModAPI.Ingame.IMyTerminalBlock;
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
                var tb = b as Sandbox.ModAPI.Ingame.IMyTerminalBlock;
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

        private bool ValidateBlockAction(MyCubeGrid grid, string simple, out string error)
        {
            error = null;
            var parts = simple.Split('|');
            if (parts.Length < 2) return true;

            string action = parts[0];
            string blockName = parts[1];

            if (action == "INVOKE" || action == "ACTIVATE" || action == "SET_PROP" ||
                action == "GET_PROP" || action == "LIST_PROPS")
            {
                var block = FindBlockInGrid(grid, blockName);
                if (block == null)
                {
                    error = $"Bloque '{blockName}' no encontrado en '{grid.DisplayName}'";
                    return false;
                }
                if (IsProtectedPb(block))
                {
                    var tb = block as Sandbox.ModAPI.Ingame.IMyTerminalBlock;
                    error = $"No puedo modificar el bloque programable de control '{tb?.CustomName}'";
                    return false;
                }
                if (action == "INVOKE" && parts.Length >= 3)
                    return ValidateInvoke(grid, blockName, parts[2], out error);
            }
            return true;
        }

        private void PollStateFromLastPb()
        {
            try
            {
                if (_lastPb == null || _lastPb.CubeGrid == null) return;
                var pbData = _lastPb.CustomData;
                if (string.IsNullOrEmpty(pbData) || !pbData.StartsWith("STATE|")) return;
                ProcessState(pbData);
                _lastPb.CustomData = "";
            }
            catch (Exception ex) { Dbg("ERROR PollState: " + ex); }
        }

        private void ProcessState(string stateData)
        {
            var parts = stateData.Split('|');
            if (parts.Length < 4) return;

            if (parts[1] == "GET")
            {
                var blockName = parts[2];
                var prop = parts[3];
                var value = parts.Length > 4 ? parts[4] : "";
                _stateCache[$"{blockName}|{prop}"] = value;
                Dbg($"STATE {blockName}.{prop} = {value}");
                ShowChat($"{blockName}.{prop} = {value}");
            }
            else if (parts[1] == "LIST")
            {
                var blockName = parts[2];
                var props = parts.Length > 3 ? parts[3] : "";
                _stateCache[$"{blockName}|_list"] = props;
                Dbg($"STATE {blockName} props: {props}");
                ShowChat($"Propiedades de {blockName}: {props}");
            }
        }
    }
}
