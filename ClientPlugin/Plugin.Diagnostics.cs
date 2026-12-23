using System;
using System.IO;

namespace ClientPlugin
{
    public partial class Plugin
    {
        private long _lastPromptTokens;
        private long _lastGenTokens;
        private long _lastInferenceMs;
        private string _lastPromptText = "";
        private string _lastRawResponse = "";
        private string _lastPlanJson = "";
        private string _lastExecutionResult = "";
        private int _ordersProcessed;
        private int _ordersWithValidJson;
        private int _ordersWithNoAction;
        private int _ordersWithUnknownAction;
        private int _ordersWithHallucinatedCode;
        private int _ordersWithExecutionError;

        private static readonly string DiagnosticsLog =
            Path.Combine(PluginDir, "seai_diagnostics.log");

        private static void Diag(string msg)
        {
            try { File.AppendAllText(DiagnosticsLog, $"{DateTime.Now:HH:mm:ss.fff} {msg}\n"); } catch { }
        }

        private void RecordInferenceStart(string prompt)
        {
            _lastPromptText = prompt;
            _lastPromptTokens = (long)(prompt.Length / 4.0);
        }

        private void RecordInferenceEnd(string rawResponse, long genTokens, long ms)
        {
            _lastRawResponse = rawResponse;
            _lastGenTokens = genTokens;
            _lastInferenceMs = ms;
        }

        private void LogOrderSummary()
        {
            _ordersProcessed++;
            string codes = string.Join(",", _blockCodeMap.Keys);
            Diag("=== ORDER ===");
            Diag($"Order: {_lastOrderText}");
            Diag($"Context: {_lastPromptTokens}~tok | Blocks:{_blockCodeMap.Count} | Codes:[{codes}]");
            Diag($"Gen: {_lastGenTokens}tok | {_lastInferenceMs}ms");
            Diag($"Plan: {_lastPlanJson}");
            Diag($"Result: {_lastExecutionResult}");
            Diag($"Stats: orders={_ordersProcessed} validJson={_ordersWithValidJson} noAction={_ordersWithNoAction} unknownAction={_ordersWithUnknownAction} hallucinated={_ordersWithHallucinatedCode} execErr={_ordersWithExecutionError}");
        }

        private void DetectHallucination(string planJson)
        {
            if (string.IsNullOrEmpty(planJson)) return;
            var idx = 0;
            while ((idx = planJson.IndexOf('"', idx)) >= 0)
            {
                int end = planJson.IndexOf('"', idx + 1);
                if (end < 0) break;
                var token = planJson.Substring(idx + 1, end - idx - 1);
                if (token.Length >= 2 && token.Length <= 4 &&
                    char.IsLetter(token[0]) && char.IsDigit(token[token.Length - 1]))
                {
                    if (!_blockCodeMap.ContainsKey(token))
                    {
                        _ordersWithHallucinatedCode++;
                        Diag($"HALLUCINATED CODE: '{token}' not in [{string.Join(",", _blockCodeMap.Keys)}]");
                    }
                }
                idx = end + 1;
            }
        }
    }
}
