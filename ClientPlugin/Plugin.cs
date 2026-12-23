using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using Sandbox.ModAPI.Ingame;
using VRage.Game.ModAPI;
using VRage.Plugins;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin
{
    public partial class Plugin : IPlugin
    {
        public const string Name = "SeAiController";

        private static readonly string PluginDir =
            Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? ".";

        private static readonly string ModelPath =
            Path.Combine(PluginDir, "models", "gguf");

        private static readonly string DebugLog =
            Path.Combine(PluginDir, "seai_debug.log");

        private bool _ready;
        private const string PbName = "[AI_CTRL]";
        private const float SuitAntennaRange = 200f;
        private const int MaxBatchSize = 50;

        private class Order { public string Text; public string TargetGrid; }
        private readonly ConcurrentQueue<Order> _inputQueue = new();
        private readonly ConcurrentQueue<(string text, string targetGrid)> _outputQueue = new();
        private readonly ConcurrentQueue<(string planJson, string orderText, string targetGrid, int step, string observations)> _planQueue = new();

        private sealed class ScheduledAction
        {
            public DateTime ExecuteAtUtc;
            public string ActionJson;
            public string TargetGrid;
            public string Description;
        }
        private readonly List<ScheduledAction> _scheduledActions = new();

        private bool _inferenceBusy;
        private bool _chatSubscribed;
        private bool _dumped;
        private Sandbox.ModAPI.Ingame.IMyProgrammableBlock _lastPb;
        private string _lastSentPayload, _lastSentGrid;
        private readonly Dictionary<string, string> _stateCache = new();

        public Plugin() { Dbg("Constructor ejecutado"); }

        public void Init(object gameInstance)
        {
            Dbg("Init ejecutado");
            Dbg($"PluginDir: {PluginDir}");
            Dbg($"ModelPath: {ModelPath}");

            try
            {
                Dbg("Cargando modelo GGUF con LLamaSharp (Vulkan/CUDA)...");
                LoadModelManual();
                _ready = true;
                Dbg("Modelo GGUF y contexto cargados.");
            }
            catch (Exception ex) { Dbg("ERROR Init: " + ex); }
            TrySubscribeChat();
        }

        private void TrySubscribeChat()
        {
            if (_chatSubscribed) return;
            if (MyAPIGateway.Utilities == null) return;
            try
            {
                MyAPIGateway.Utilities.MessageEntered += OnMessageEntered;
                _chatSubscribed = true;
                Dbg("Suscrito al chat. Prefijos: 'ai ' o 'ia '");
            }
            catch (Exception ex) { Dbg("ERROR suscripción chat: " + ex); }
        }

        private void OnMessageEntered(string messageText, ref bool sendToOthers)
        {
            if (string.IsNullOrEmpty(messageText)) return;
            string order = null;
            if (messageText.StartsWith("ai ", StringComparison.OrdinalIgnoreCase)) order = messageText.Substring(3);
            else if (messageText.StartsWith("ia ", StringComparison.OrdinalIgnoreCase)) order = messageText.Substring(3);
            else return;
            sendToOthers = false;
            order = order.Trim();
            if (order.Length == 0) return;

            string targetGrid = null;
            if (order.StartsWith("@"))
            {
                int space = order.IndexOf(' ');
                if (space > 1) { targetGrid = order.Substring(1, space - 1).Trim(); order = order.Substring(space + 1).Trim(); }
            }
            if (order.Length == 0) return;
            _inputQueue.Enqueue(new Order { Text = order, TargetGrid = targetGrid });
            Dbg($"Orden: \"{order}\" @{(targetGrid ?? "(auto)")}");
        }

        public void Update()
        {
            if (!_ready) return;
            if (MyAPIGateway.Session == null) return;
            if (MyAPIGateway.Input == null) return;
            if (MyAPIGateway.Session.Player == null) return;

            if (!_dumped) { _dumped = true; DumpGridsAndPbs(); }
            TrySubscribeChat();

            try
            {
                PollStateFromLastPb();
                ProcessActiveSequences();
                ProcessScheduledActions();
                CheckGridAlerts();

                if (_inputQueue.TryDequeue(out var ord) && !_inferenceBusy)
                {
                    var text = ord.Text;
                    var targetGrid = ord.TargetGrid;

                    string lowerTrim = text.Trim().ToLowerInvariant();
                    if (lowerTrim == "nueva charla" || lowerTrim == "olvida todo" || lowerTrim == "limpiar memoria" || lowerTrim == "reset")
                    {
                        ClearChatHistory("comando manual");
                        _activeSequences.Clear();
                        _scheduledActions.Clear();
                        ShowChat("Memoria de conversación y secuencias reiniciadas.");
                        return;
                    }
                    if (lowerTrim == "cancela secuencia" || lowerTrim == "cancelar secuencia" || lowerTrim == "detener secuencia" || lowerTrim == "abortar")
                    {
                        int cancelled = _activeSequences.Count;
                        _activeSequences.Clear();
                        ShowChat(cancelled > 0 ? $"Secuencias canceladas ({cancelled})." : "No había secuencias activas.");
                        return;
                    }
                    var (pb, grid) = FindTarget(targetGrid);
                    string gridName = grid?.DisplayName;
                    long gridId = grid?.EntityId ?? 0;

                    _lastOrderText = text;
                    _lastShipSummary = grid != null ? BuildFullShipReport(grid) : "";

                    bool answeredLocally = false;
                    if (grid != null)
                    {
                        string localAnswer = TryAnswerLocalQuery(text, grid);
                        if (localAnswer != null)
                        {
                            Dbg($"[planner] respuesta local: {localAnswer}");
                            RecordChatTurn(gridId, text, $"SAY: {localAnswer}");
                            _outputQueue.Enqueue((localAnswer, gridName));
                            answeredLocally = true;
                        }
                    }

                    if (!answeredLocally && grid != null && TryStartLearnedSequence(text, grid, out string seqMsg))
                    {
                        Dbg($"[sequence] Secuencia aprendida iniciada: {seqMsg}");
                        RecordChatTurn(gridId, text, $"SEQUENCE: {seqMsg}");
                        _outputQueue.Enqueue((seqMsg, gridName));
                        answeredLocally = true;
                    }

                    if (!answeredLocally)
                    {
                        _inferenceBusy = true;
                        string blocksList = grid != null ? BuildBlocksList(grid, text) : "";


                        Task.Run(() =>
                        {
                            try
                            {
                                string planJson = PlanActions(text, blocksList, gridId);
                                _lastPlanJson = planJson;
                                _ordersWithValidJson++;
                                DetectHallucination(planJson);
                                Dbg($"[planner] {planJson}");
                                _planQueue.Enqueue((planJson, text, gridName, 1, ""));
                            }
                            catch (Exception ex) { Dbg("ERROR task: " + ex); }
                            finally { _inferenceBusy = false; }
                        });
                    }
                }

                while (_planQueue.TryDequeue(out var plan))
                {
                    var (_, grid) = FindTarget(plan.targetGrid);
                    if (grid == null)
                    {
                        ShowChat("No encontré ninguna grilla activa en rango, capitán.");
                        continue;
                    }

                    // Detectar si el LLM pidió un paso de inspección (ReAct)
                    var newObs = TryExecuteInspectActions(plan.planJson, grid);
                    if (newObs.Count > 0 && plan.step < 3 && !_inferenceBusy)
                    {
                        string combinedObs = string.IsNullOrWhiteSpace(plan.observations)
                            ? string.Join("\n", newObs)
                            : plan.observations + "\n" + string.Join("\n", newObs);

                        Dbg($"[react] Paso {plan.step} -> Observación: {string.Join(" | ", newObs)}");

                        _inferenceBusy = true;
                        string blocksList = BuildBlocksList(grid, plan.orderText);
                        long gridId = grid.EntityId;
                        int nextStep = plan.step + 1;

                        Task.Run(() =>
                        {
                            try
                            {
                                string nextJson = PlanActions(plan.orderText, blocksList, gridId, combinedObs);
                                _lastPlanJson = nextJson;
                                Dbg($"[planner step {nextStep}] {nextJson}");
                                _planQueue.Enqueue((nextJson, plan.orderText, plan.targetGrid, nextStep, combinedObs));
                            }
                            catch (Exception ex) { Dbg("ERROR react task: " + ex); }
                            finally { _inferenceBusy = false; }
                        });
                        continue;
                    }

                    var immediateResults = ExecutePlan(plan.planJson, grid, out bool sentToPb);
                    _lastExecutionResult = string.Join(" | ", immediateResults);
                    if (!sentToPb)
                    {
                        string summary = immediateResults.Count > 0
                            ? $"{plan.planJson} -> {_lastExecutionResult}"
                            : plan.planJson;
                        RecordChatTurn(grid.EntityId, plan.orderText, summary);
                    }
                    LogOrderSummary();
                    if (!sentToPb && immediateResults.Count > 0)
                        FormatAndShowResponse(immediateResults);
                }

                while (_outputQueue.TryDequeue(out var result))
                {
                    if (!string.IsNullOrEmpty(result.text)) ShowChat(result.text);
                }
            }
            catch (Exception ex) { Dbg("ERROR Update: " + ex.GetType().Name + ": " + ex.Message); }
        }

        private static string BuildChatMl(string system, string user) =>
            $"<|im_start|>system\n{system}<|im_end|>\n<|im_start|>user\n{user}<|im_end|>\n<|im_start|>assistant\n";

        private void ProcessScheduledActions()
        {
            if (_scheduledActions.Count == 0) return;

            var now = DateTime.UtcNow;
            var due = new List<ScheduledAction>();
            for (int i = _scheduledActions.Count - 1; i >= 0; i--)
            {
                if (_scheduledActions[i].ExecuteAtUtc <= now)
                {
                    due.Add(_scheduledActions[i]);
                    _scheduledActions.RemoveAt(i);
                }
            }

            // Ejecutar en orden cronológico original
            due.Reverse();
            foreach (var item in due)
            {
                var (_, grid) = FindTarget(item.TargetGrid, silent: true);
                if (grid == null) continue;

                Dbg($"[schedule] Ejecutando paso diferido: {item.ActionJson}");
                var res = ExecutePlan(item.ActionJson, grid, out bool sentToPb);
                if (!sentToPb && res.Count > 0)
                    FormatAndShowResponse(res);
            }
        }

        private List<string> TryExecuteInspectActions(string json, MyCubeGrid grid)
        {
            var obs = new List<string>();
            var actions = ParseMultipleJsons(json);
            foreach (var a in actions)
            {
                var act = GetAction(a);
                if (act == "INSPECT_BLOCK")
                {
                    var blk = Extract(a, "block");
                    if (string.IsNullOrEmpty(blk) || blk == "0")
                    {
                        var arr = ExtractStringArray(a, "blocks");
                        if (arr.Count > 0) blk = arr[0];
                    }
                    obs.Add(InspectBlockSchemaAndValues(grid, blk));
                }
                else if (act == "INSPECT_INVENTORY")
                {
                    var blk = Extract(a, "block");
                    if (string.IsNullOrEmpty(blk) || blk == "0") blk = "ALL";
                    obs.Add(InspectBlockInventory(grid, blk));
                }
            }
            return obs;
        }

        private void DumpGridsAndPbs()
        {
            try
            {
                int grids = 0, pbs = 0;
                foreach (var entity in MyEntities.GetEntities())
                {
                    if (entity is MyCubeGrid grid)
                    {
                        grids++;
                        foreach (var block in GetConstructBlocks(grid))
                        {
                            if (block is Sandbox.ModAPI.Ingame.IMyProgrammableBlock pb)
                            {
                                pbs++;
                                Dbg($"PB: '{pb.CustomName}' en '{grid.DisplayName}' (IsStatic={grid.IsStatic})");
                            }
                        }
                    }
                }
                Dbg($"Total: {grids} grids, {pbs} PB(s)");
            }
            catch (Exception ex) { Dbg("ERROR DumpGridsAndPbs: " + ex); }
        }

        public void Dispose()
        {
            if (_chatSubscribed) { try { MyAPIGateway.Utilities.MessageEntered -= OnMessageEntered; } catch { } _chatSubscribed = false; }
            DisposeInference();
            Dbg("Plugin desechado");
        }
    }
}
