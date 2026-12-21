using System;
using System.Collections.Generic;
using System.Text;

namespace ClientPlugin
{
    public partial class Plugin
    {
        private readonly List<(string role, string text)> _chatHistory = new();
        private const int MaxChatHistoryTurns = 6;

        private const string NarratorSystemPrompt =
            "Eres la IA de a bordo de una nave espacial en Space Engineers, con personalidad calma, inteligente y ligeramente formal (estilo JARVIS / HAL 9000). " +
            "Responde siempre en español natural, directo y conciso (1 a 3 frases máximo). Dirígete al jugador como 'capitán'. " +
            "No escribas prefijos como 'IA:' ni comillas alrededor de tu respuesta. " +
            "Si recibes resultados de acciones ejecutadas en la nave, confírmalos con naturalidad sin repetir códigos técnicos (como OK, SET_PROP o INVOKE). " +
            "Si hubo errores, explícalos brevemente y sugiere revisar el sistema afectado. " +
            "Si el capitán te hace una pregunta general o conversa contigo, responde usando el estado actual de la nave y el historial reciente.";

        private void RecordChatTurn(string role, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            lock (_chatHistory)
            {
                _chatHistory.Add((role, text.Trim()));
                while (_chatHistory.Count > MaxChatHistoryTurns * 2)
                    _chatHistory.RemoveAt(0);
            }
        }

        private string BuildConversationHistoryBlock()
        {
            lock (_chatHistory)
            {
                if (_chatHistory.Count == 0) return "";
                var sb = new StringBuilder("Historial reciente:\n");
                foreach (var (role, text) in _chatHistory)
                    sb.AppendLine($"{role}: {text}");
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

            RecordChatTurn("Capitán", order);
            RecordChatTurn("IA", reply);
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

            RecordChatTurn("Capitán", userMessage);
            RecordChatTurn("IA", reply);
            return reply;
        }
    }
}
