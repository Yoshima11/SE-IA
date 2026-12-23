using System;
using System.Collections.Generic;
using System.Text;

namespace ClientPlugin
{
    public partial class Plugin
    {
        private sealed class ConversationTurn
        {
            public DateTime TimestampUtc;
            public string UserOrder;
            public string AssistantSummary;
            public string SpokenReply;
        }

        private readonly List<ConversationTurn> _chatHistory = new();
        private long _chatHistoryGridId = 0;
        private const int MaxChatHistoryTurns = 6;
        private static readonly TimeSpan ChatHistoryTtl = TimeSpan.FromMinutes(5);

        private const string NarratorSystemPrompt =
            "Eres la IA de a bordo de una nave espacial en Space Engineers, con personalidad calma, inteligente y ligeramente formal (estilo JARVIS / HAL 9000). " +
            "Responde siempre en español natural, directo y conciso (1 a 3 frases máximo). Dirígete al jugador como 'capitán'. " +
            "No escribas prefijos como 'IA:' ni comillas alrededor de tu respuesta. " +
            "Si recibes resultados de acciones ejecutadas en la nave, confírmalos con naturalidad sin repetir códigos técnicos (como OK, SET_PROP o INVOKE). " +
            "Si hubo errores, explícalos brevemente y sugiere revisar el sistema afectado. " +
            "Si el capitán te hace una pregunta general o conversa contigo, responde usando el estado actual de la nave y el historial reciente.";

        private void ClearChatHistory(string reason = null)
        {
            lock (_chatHistory)
            {
                if (_chatHistory.Count > 0 && !string.IsNullOrEmpty(reason))
                    Dbg($"[memory] Historial limpiado ({reason})");
                _chatHistory.Clear();
            }
        }

        private void EnsureChatHistoryValid(long currentGridId)
        {
            lock (_chatHistory)
            {
                if (currentGridId != 0 && _chatHistoryGridId != 0 && currentGridId != _chatHistoryGridId)
                    ClearChatHistory($"cambio de grilla {_chatHistoryGridId} -> {currentGridId}");

                if (currentGridId != 0)
                    _chatHistoryGridId = currentGridId;

                if (_chatHistory.Count > 0)
                {
                    var cutoff = DateTime.UtcNow - ChatHistoryTtl;
                    int removed = _chatHistory.RemoveAll(t => t.TimestampUtc < cutoff);
                    if (removed > 0)
                        Dbg($"[memory] Expirados {removed} turnos antiguos (>5 min)");
                }
            }
        }

        private void RecordChatTurn(long gridId, string userOrder, string assistantSummary, string spokenReply = null)
        {
            if (string.IsNullOrWhiteSpace(userOrder)) return;
            EnsureChatHistoryValid(gridId);

            string cleanSummary = (assistantSummary ?? "").Trim();
            if (cleanSummary.Length > 260)
                cleanSummary = cleanSummary.Substring(0, 260) + "...";

            lock (_chatHistory)
            {
                _chatHistory.Add(new ConversationTurn
                {
                    TimestampUtc = DateTime.UtcNow,
                    UserOrder = userOrder.Trim(),
                    AssistantSummary = cleanSummary,
                    SpokenReply = (spokenReply ?? cleanSummary).Trim()
                });

                while (_chatHistory.Count > MaxChatHistoryTurns)
                    _chatHistory.RemoveAt(0);
            }
        }

        private string FormatChatHistoryBlock()
        {
            lock (_chatHistory)
            {
                if (_chatHistory.Count == 0) return "";
                var sb = new StringBuilder();
                sb.AppendLine("Recent conversation:");
                foreach (var t in _chatHistory)
                {
                    sb.AppendLine($"- User: {t.UserOrder}");
                    if (!string.IsNullOrEmpty(t.AssistantSummary))
                        sb.AppendLine($"  Assistant: {t.AssistantSummary}");
                }
                sb.AppendLine();
                return sb.ToString();
            }
        }

        private string BuildConversationHistoryBlock()
        {
            lock (_chatHistory)
            {
                if (_chatHistory.Count == 0) return "";
                var sb = new StringBuilder("Historial reciente:\n");
                foreach (var t in _chatHistory)
                {
                    sb.AppendLine($"Capitán: {t.UserOrder}");
                    if (!string.IsNullOrEmpty(t.SpokenReply))
                        sb.AppendLine($"IA: {t.SpokenReply}");
                }
                return sb.ToString();
            }
        }

        private static string CleanNarratorOutput(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            var s = raw.Trim().Trim('"');
            if (s.StartsWith("IA:", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(3).Trim();
            return s;
        }

        private string NarrateExecution(string order, string rawResults, string shipSummary)
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(shipSummary))
                sb.AppendLine($"Estado actual de la nave: {shipSummary}");
            sb.AppendLine($"Orden del capitán: {order}");
            sb.AppendLine($"Resultado técnico del sistema: {rawResults}");
            sb.Append("Respuesta hablada al capitán:");

            string reply = CleanNarratorOutput(GenerateConversational(NarratorSystemPrompt, sb.ToString(), maxNewTokens: 100));
            if (string.IsNullOrWhiteSpace(reply) || reply.StartsWith("Error:", StringComparison.OrdinalIgnoreCase))
                return $"Afirmativo, capitán. {rawResults.Replace("Completado: ", "").Replace(" | Errores: ", ". Atención: ")}.";

            return reply;
        }

        private string ChatWithAi(string userMessage, string shipSummary)
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(shipSummary))
                sb.AppendLine($"Telemetría de la nave: {shipSummary}");
            string history = BuildConversationHistoryBlock();
            if (!string.IsNullOrEmpty(history))
                sb.AppendLine(history);
            sb.AppendLine($"Capitán: {userMessage}");
            sb.Append("Respuesta hablada al capitán:");

            string reply = CleanNarratorOutput(GenerateConversational(NarratorSystemPrompt, sb.ToString(), maxNewTokens: 150));
            if (string.IsNullOrWhiteSpace(reply) || reply.StartsWith("Error:", StringComparison.OrdinalIgnoreCase))
                return "Sistemas operativos, capitán, aunque mis módulos de comunicación presentan interferencias.";

            RecordChatTurn(_chatHistoryGridId, userMessage, $"CHAT: {reply}", reply);
            return reply;
        }
    }
}
