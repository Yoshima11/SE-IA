using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.ML.OnnxRuntimeGenAI;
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

        private Model _model;
        private Tokenizer _tokenizer;
        private bool _ready;

        private const string ModelPath = "/home/eduardo/Programas/SE-IA/models/qwen2.5-1.5b";
        private const string DebugLog  = "/home/eduardo/Programas/SE-IA/seai_debug.log";
        private const string PbName    = "[AI_CTRL]";
        private const float SuitAntennaRange = 200f;
        private const int MaxBlocksInContext = 10;
        private const int MaxBatchSize = 20;

        private class Order
        {
            public string Text;
            public string TargetGrid;
        }

        private readonly ConcurrentQueue<Order> _inputQueue = new();
        private readonly ConcurrentQueue<(string json, string targetGrid)> _outputQueue = new();
        private bool _inferenceBusy;
        private bool _chatSubscribed;
        private bool _dumped;

        private Sandbox.ModAPI.Ingame.IMyProgrammableBlock _lastPb;
        private string _lastSentPayload;
        private string _lastSentGrid;
        private readonly Dictionary<string, string> _stateCache = new();

        public Plugin() { Dbg("Constructor ejecutado"); }

        public void Init(object gameInstance)
        {
            Dbg("Init ejecutado");
            try
            {
                Dbg("Cargando modelo ONNX...");
                _model = new Model(ModelPath);
                _tokenizer = new Tokenizer(_model);
                Dbg("Modelo y tokenizer cargados.");
                _ready = true;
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
            if (messageText.StartsWith("ai ", StringComparison.OrdinalIgnoreCase))
                order = messageText.Substring(3);
            else if (messageText.StartsWith("ia ", StringComparison.OrdinalIgnoreCase))
                order = messageText.Substring(3);
            else return;

            sendToOthers = false;
            order = order.Trim();
            if (order.Length == 0) return;

            string targetGrid = null;
            if (order.StartsWith("@"))
            {
                int space = order.IndexOf(' ');
                if (space > 1)
                {
                    targetGrid = order.Substring(1, space - 1).Trim();
                    order = order.Substring(space + 1).Trim();
                }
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

            if (!_dumped)
            {
                _dumped = true;
                DumpGridsAndPbs();
            }

            TrySubscribeChat();

            try
            {
                PollStateFromLastPb();

                if (_inputQueue.TryDequeue(out var ord))
                {
                    if (!_inferenceBusy)
                    {
                        _inferenceBusy = true;
                        var text = ord.Text;
                        var targetGrid = ord.TargetGrid;

                        var (pb, grid) = FindTarget(targetGrid);
                        string gridContext = grid != null ? BuildFilteredContext(grid, text) : "";
                        string resolvedGridName = grid?.DisplayName;

                        Task.Run(() =>
                        {
                            try
                            {
                                var json = GenerateResponse(text, gridContext);
                                Dbg("Inferencia terminada: " + json);
                                _outputQueue.Enqueue((json, resolvedGridName));
                            }
                            catch (Exception ex) { Dbg("ERROR task: " + ex); }
                            finally { _inferenceBusy = false; }
                        });
                    }
                    else _inputQueue.Enqueue(ord);
                }

                while (_outputQueue.TryDequeue(out var result))
                {
                    Dbg("JSON: " + result.json);
                    SendToPb(result.json, result.targetGrid);
                }
            }
            catch (Exception ex)
            {
                Dbg("ERROR Update: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static string BuildChatMl(string system, string user) =>
            $"<|im_start|>system\n{system}<|im_end|>\n" +
            $"<|im_start|>user\n{user}<|im_end|>\n" +
            $"<|im_start|>assistant\n";

        public string GenerateResponse(string userPrompt, string gridContext)
        {
            if (_model == null || _tokenizer == null) return "Error: Modelo no cargado.";
            try
            {
                var fullUser = string.IsNullOrEmpty(gridContext)
                    ? userPrompt
                    : $"{gridContext}\nUser: {userPrompt}";

                Dbg("CONTEXTO:\n" + fullUser);

                var prompt = BuildChatMl(SystemPrompt, fullUser);
                using var sequences = _tokenizer.Encode(prompt);
                int promptLen = sequences[0].Length;

                using var gp = new GeneratorParams(_model);
                gp.SetSearchOption("max_length", promptLen + 256);
                gp.SetSearchOption("do_sample", false);

                using var gen = new Generator(_model, gp);
                gen.AppendTokenSequences(sequences);
                while (!gen.IsDone()) gen.GenerateNextToken();

                var full = gen.GetSequence(0);
                var responseTokens = full[promptLen..];
                var text = _tokenizer.Decode(responseTokens.ToArray())
                    .Replace("<|im_end|>", "").Replace("<|endoftext|>", "").Trim();
                return text;
            }
            catch (Exception ex) { Dbg("ERROR inferencia: " + ex); return "Error: " + ex.Message; }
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
                        foreach (var block in grid.GetFatBlocks<MyCubeBlock>())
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
            if (_chatSubscribed)
            {
                try { MyAPIGateway.Utilities.MessageEntered -= OnMessageEntered; } catch { }
                _chatSubscribed = false;
            }
            _tokenizer?.Dispose();
            _model?.Dispose();
            Dbg("Plugin desechado");
        }
    }
}
