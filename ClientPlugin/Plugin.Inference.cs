using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Tokenizers.HuggingFace.Tokenizer;

namespace ClientPlugin
{
    public partial class Plugin
    {
        private InferenceSession _session;
        private Tokenizer _hfTokenizer;
        private DenseTensor<float>[] _cachedSysKey;
        private DenseTensor<float>[] _cachedSysVal;
        private int _cachedSysLen;
        private string _cachedSysPromptText;
        private int _numLayers, _numKvHeads, _headDim, _vocabSize;
        private bool _needsInputIds = true, _needsAttentionMask = true, _needsPositionIds = false;
        private readonly object _inferenceLock = new object();
        private const int EosImEnd = 151645, EosEndOfText = 151643;

        private void LoadModelManual()
        {
            var tokenizerPath = Path.Combine(ModelPath, "tokenizer.json");
            if (!File.Exists(tokenizerPath)) throw new FileNotFoundException("tokenizer.json not found", tokenizerPath);
            _hfTokenizer = Tokenizer.FromFile(tokenizerPath);
            Dbg("Tokenizer HuggingFace cargado.");
            ReadModelMetadata();
            var gpu = DetectGpu();
            Dbg($"GPU detectada: {gpu}");
            var modelFile = Path.Combine(ModelPath, "model.onnx");
            if (!File.Exists(modelFile)) throw new FileNotFoundException("model.onnx not found", modelFile);

            string providerUsed = "cpu";
            InferenceSession session = null;

            if (gpu == GpuType.Nvidia && EnsureOnnxRuntimeLoaded("native_cuda") != null)
            {
                var o = CreateBaseOptions();
                try { o.AppendExecutionProvider_CUDA(0); session = TryCreateSession(o, modelFile); if (session != null) providerUsed = "cuda"; }
                catch (Exception ex) { Dbg("CUDA EP falló: " + ex.Message); }
            }
            else if (gpu == GpuType.Amd && EnsureOnnxRuntimeLoaded("native_rocm") != null)
            {
                var o = CreateBaseOptions();
                try { o.AppendExecutionProvider_MIGraphX(0); session = TryCreateSession(o, modelFile); if (session != null) providerUsed = "migraphx"; }
                catch (Exception ex) { Dbg("MIGraphX EP falló: " + ex.Message); }
            }

            if (session == null)
            {
                Dbg("Fallback a CPU.");
                EnsureOnnxRuntimeLoaded("native_cpu");
                var o = CreateBaseOptions();
                session = TryCreateSession(o, modelFile);
                if (session != null) providerUsed = "cpu";
            }

            if (session == null) throw new Exception("No se pudo crear InferenceSession.");

            _session = session;
            Dbg($"InferenceSession creada. Provider: {providerUsed}");
            _needsInputIds = _session.InputMetadata.ContainsKey("input_ids");
            _needsAttentionMask = _session.InputMetadata.ContainsKey("attention_mask");
            _needsPositionIds = _session.InputMetadata.ContainsKey("position_ids");
            Dbg($"Inputs: input_ids={_needsInputIds}, attention_mask={_needsAttentionMask}, position_ids={_needsPositionIds}");
            WarmupSystemCache(PlannerSystemPrompt);
        }

        private void WarmupSystemCache(string systemPrompt)
        {
            try
            {
                var prefix = $"<|im_start|>system\n{systemPrompt}<|im_end|>\n<|im_start|>user\n";
                var prefixIds = Tokenize(prefix);
                if (prefixIds == null || prefixIds.Length == 0) return;

                var emptyKey = new DenseTensor<float>[_numLayers];
                var emptyVal = new DenseTensor<float>[_numLayers];
                for (int i = 0; i < _numLayers; i++)
                {
                    emptyKey[i] = new DenseTensor<float>(new[] { 1, _numKvHeads, 0, _headDim });
                    emptyVal[i] = new DenseTensor<float>(new[] { 1, _numKvHeads, 0, _headDim });
                }

                var (_, sysKey, sysVal) = ExecuteStep(prefixIds, emptyKey, emptyVal, pastLen: 0);
                _cachedSysKey = sysKey;
                _cachedSysVal = sysVal;
                _cachedSysLen = prefixIds.Length;
                _cachedSysPromptText = systemPrompt;
                Dbg($"Caché KV del sistema precalculado ({_cachedSysLen} tokens).");
            }
            catch (Exception ex)
            {
                _cachedSysKey = null;
                _cachedSysVal = null;
                _cachedSysLen = 0;
                Dbg("WARN WarmupSystemCache falló (se usará modo completo): " + ex.Message);
            }
        }

        private static SessionOptions CreateBaseOptions()
        {
            var o = new SessionOptions();
            o.LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_WARNING;
            o.GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL;
            return o;
        }

        private InferenceSession TryCreateSession(SessionOptions o, string modelFile)
        {
            try { return new InferenceSession(modelFile, o); }
            catch (Exception ex) { Dbg("ERROR creando InferenceSession: " + ex.Message); return null; }
        }

        private void ReadModelMetadata()
        {
            var configPath = Path.Combine(ModelPath, "genai_config.json");
            if (File.Exists(configPath))
            {
                var json = File.ReadAllText(configPath);
                _numLayers = ExtractInt(json, "num_hidden_layers", 24);
                _numKvHeads = ExtractInt(json, "num_key_value_heads", 2);
                _headDim = ExtractInt(json, "head_size", 64);
                _vocabSize = ExtractInt(json, "vocab_size", 151936);
            }
            else { _numLayers = 24; _numKvHeads = 2; _headDim = 64; _vocabSize = 151936; }
            Dbg($"Metadata: layers={_numLayers}, kvHeads={_numKvHeads}, headDim={_headDim}, vocab={_vocabSize}");
        }

        private static int ExtractInt(string json, string key, int defaultValue)
        {
            var idx = json.IndexOf($"\"{key}\"", StringComparison.Ordinal);
            if (idx < 0) return defaultValue;
            var colon = json.IndexOf(':', idx);
            if (colon < 0) return defaultValue;
            var start = colon + 1;
            while (start < json.Length && (json[start] == ' ' || json[start] == '\t')) start++;
            var end = start;
            while (end < json.Length && (char.IsDigit(json[end]) || json[end] == '-')) end++;
            return end > start && int.TryParse(json.Substring(start, end - start), out var v) ? v : defaultValue;
        }

        private string GenerateShort(string system, string user, int maxNewTokens)
        {
            if (_session == null || _hfTokenizer == null) return "Error: Modelo no cargado.";
            lock (_inferenceLock)
            {
                try
                {
                    List<int> generatedIds;

                    if (_cachedSysKey != null && _cachedSysVal != null && system == _cachedSysPromptText)
                    {
                        var userSuffix = $"{user}<|im_end|>\n<|im_start|>assistant\n";
                        var userIds = Tokenize(userSuffix);
                        if (userIds == null || userIds.Length == 0) return "Error: prompt vacío";

                        generatedIds = RunGenerationWithCache(userIds, _cachedSysKey, _cachedSysVal, _cachedSysLen, maxNewTokens, stopOnJsonClose: true);
                    }
                    else
                    {
                        var prompt = BuildChatMl(system, user);
                        var promptIds = Tokenize(prompt);
                        if (promptIds == null || promptIds.Length == 0) return "Error: prompt vacío";

                        var emptyKey = new DenseTensor<float>[_numLayers];
                        var emptyVal = new DenseTensor<float>[_numLayers];
                        for (int i = 0; i < _numLayers; i++)
                        {
                            emptyKey[i] = new DenseTensor<float>(new[] { 1, _numKvHeads, 0, _headDim });
                            emptyVal[i] = new DenseTensor<float>(new[] { 1, _numKvHeads, 0, _headDim });
                        }

                        generatedIds = RunGenerationWithCache(promptIds, emptyKey, emptyVal, initialPastLen: 0, maxNewTokens, stopOnJsonClose: true);
                    }

                    var text = DecodeTokens(generatedIds);
                    return text.Replace("<|im_end|>", "").Replace("<|endoftext|>", "").Trim();
                }
                catch (Exception ex) { Dbg("ERROR GenerateShort: " + ex); return "Error: " + ex.Message; }
            }
        }

        private List<int> RunGenerationWithCache(
            int[] inputIds,
            DenseTensor<float>[] initialKey,
            DenseTensor<float>[] initialVal,
            int initialPastLen,
            int maxNewTokens,
            bool stopOnJsonClose)
        {
            var (logits, newPastKey, newPastVal) = ExecuteStep(inputIds, initialKey, initialVal, initialPastLen);
            int nextToken = ArgMax(logits);

            var generated = new List<int> { nextToken };
            var pastKey = newPastKey;
            var pastVal = newPastVal;
            int pastLen = initialPastLen + inputIds.Length;

            while (generated.Count < maxNewTokens)
            {
                if (nextToken == EosImEnd || nextToken == EosEndOfText) break;

                if (stopOnJsonClose)
                {
                    var partial = DecodeTokens(generated);
                    if (IsJsonComplete(partial)) break;
                }

                var (logits2, newPastKey2, newPastVal2) = ExecuteStep(new[] { nextToken }, pastKey, pastVal, pastLen);
                nextToken = ArgMax(logits2);
                generated.Add(nextToken);
                pastKey = newPastKey2;
                pastVal = newPastVal2;
                pastLen++;
            }
            return generated;
        }

        public string GenerateManual(string userPrompt, string gridContext)
        {
            var user = string.IsNullOrEmpty(gridContext) ? userPrompt : $"{gridContext}\nUser: {userPrompt}";
            return GenerateShort(SystemPrompt, user, 256);
        }

        private int[] Tokenize(string text)
        {
            var encodings = _hfTokenizer.Encode(text, false);
            var first = encodings.FirstOrDefault();
            if (first == null) return Array.Empty<int>();
            return first.Ids.Select(x => (int)x).ToArray();
        }

        private string DecodeTokens(List<int> ids)
        {
            return _hfTokenizer.Decode(ids.Select(x => (uint)x), true);
        }

        private static bool IsJsonComplete(string text)
        {
            int brace = 0, bracket = 0;
            bool seenOpen = false;
            foreach (char c in text)
            {
                if (c == '{') { brace++; seenOpen = true; }
                else if (c == '}') brace--;
                else if (c == '[') { bracket++; seenOpen = true; }
                else if (c == ']') bracket--;
            }
            return seenOpen && brace == 0 && bracket == 0;
        }

        private (float[] logits, DenseTensor<float>[] newPastKey, DenseTensor<float>[] newPastVal)
            ExecuteStep(int[] inputIds, DenseTensor<float>[] pastKey, DenseTensor<float>[] pastVal, int pastLen)
        {
            var inputs = new List<NamedOnnxValue>();
            if (_needsInputIds)
            {
                var ids = new long[inputIds.Length];
                for (int i = 0; i < inputIds.Length; i++) ids[i] = inputIds[i];
                inputs.Add(NamedOnnxValue.CreateFromTensor("input_ids", new DenseTensor<long>(ids, new[] { 1, inputIds.Length })));
            }
            if (_needsAttentionMask)
            {
                int total = pastLen + inputIds.Length;
                var mask = new long[total];
                for (int i = 0; i < total; i++) mask[i] = 1;
                inputs.Add(NamedOnnxValue.CreateFromTensor("attention_mask", new DenseTensor<long>(mask, new[] { 1, total })));
            }
            if (_needsPositionIds)
            {
                var pos = new long[inputIds.Length];
                for (int i = 0; i < inputIds.Length; i++) pos[i] = pastLen + i;
                inputs.Add(NamedOnnxValue.CreateFromTensor("position_ids", new DenseTensor<long>(pos, new[] { 1, inputIds.Length })));
            }
            for (int i = 0; i < _numLayers; i++)
            {
                inputs.Add(NamedOnnxValue.CreateFromTensor($"past_key_values.{i}.key", pastKey[i]));
                inputs.Add(NamedOnnxValue.CreateFromTensor($"past_key_values.{i}.value", pastVal[i]));
            }

            using var results = _session.Run(inputs);
            float[] logits = null;
            var newPastKey = new DenseTensor<float>[_numLayers];
            var newPastVal = new DenseTensor<float>[_numLayers];
            foreach (var r in results)
            {
                if (r.Name == "logits")
                {
                    var t = r.AsTensor<float>();
                    int seqLen = (int)t.Dimensions[1];
                    int vocab = (int)t.Dimensions[2];
                    logits = new float[vocab];
                    for (int v = 0; v < vocab; v++) logits[v] = t[0, seqLen - 1, v];
                }
                else if (r.Name.StartsWith("present."))
                {
                    var parts = r.Name.Split('.');
                    if (parts.Length != 3 || !int.TryParse(parts[1], out var layer)) continue;
                    if (layer < 0 || layer >= _numLayers) continue;
                    var dense = r.AsTensor<float>().ToDenseTensor();
                    if (parts[2] == "key") newPastKey[layer] = dense;
                    else if (parts[2] == "value") newPastVal[layer] = dense;
                }
            }
            return (logits, newPastKey, newPastVal);
        }

        private static int ArgMax(float[] logits)
        {
            int best = 0; float bestVal = float.NegativeInfinity;
            for (int i = 0; i < logits.Length; i++) if (logits[i] > bestVal) { bestVal = logits[i]; best = i; }
            return best;
        }

        private void DisposeInference()
        {
            try { _session?.Dispose(); } catch { }
            _session = null;
            _hfTokenizer = null;
            _cachedSysKey = null;
            _cachedSysVal = null;
            _cachedSysLen = 0;
        }
    }
}
