using System;

namespace ClientPlugin
{
    public partial class Plugin
    {
        private enum OrderKind { Action, Question, Mixed, Chat }

        private OrderKind Classify(string order)
        {
            var lower = (order ?? "").ToLowerInvariant();
            bool hasQuestion = lower.Contains("?") ||
                lower.Contains("qué") || lower.Contains("que ") || lower.Contains("cuál") ||
                lower.Contains("cómo") || lower.Contains("cuánto") || lower.Contains("cuánta") ||
                lower.Contains("dónde") || lower.Contains("estado") || lower.Contains("info") ||
                lower.Contains("dime") || lower.Contains("muestra") || lower.Contains("hay") ||
                lower.Contains("what") || lower.Contains("how") || lower.Contains("which");

            bool hasAction = lower.Contains("enciende") || lower.Contains("apaga") ||
                lower.Contains("pon") || lower.Contains("sube") || lower.Contains("baja") ||
                lower.Contains("mueve") || lower.Contains("gira") || lower.Contains("detén") ||
                lower.Contains("activa") || lower.Contains("desactiva") || lower.Contains("abre") ||
                lower.Contains("cierra") || lower.Contains("inicia") || lower.Contains("lanza") ||
                lower.Contains("cambia") || lower.Contains("renombra") || lower.Contains("quita") ||
                lower.Contains("turn on") || lower.Contains("turn off") || lower.Contains("set") ||
                lower.Contains("stop") || lower.Contains("start");

            if (hasQuestion && hasAction) return OrderKind.Mixed;
            if (hasQuestion) return OrderKind.Question;
            if (hasAction) return OrderKind.Action;
            return OrderKind.Chat;
        }
    }
}
