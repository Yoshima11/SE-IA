#!/usr/bin/env python3
"""
fix_chat_ux.py
Unifica y mejora los mensajes de chat del plugin SE-IA (estilo computadora de nave Star Trek):
1) Plugin.Prompt.cs: ShowChat(msg, sender) con nombre de nave/base como emisor y
   deduplicación automática de mensajes idénticos en ventana de 2.5 s.
2) Plugin.cs: pasa result.targetGrid a ShowChat y limpia la frase fija "capitán".
3) Plugin.Narrator.cs: ajusta NarratorSystemPrompt a estilo computadora de nave Star Trek
   y limpia fallbacks con "capitán".
4) Plugin.Executor.cs: elimina "Afirmativo, capitán." en éxitos rápidos de FormatAndShowResponse,
   pasa el mensaje limpio, y corrige textos técnicos/mezcla de idioma.
5) Plugin.Inventory.cs: convierte respuestas de gases e inventario en frases naturales
   sin perder exactitud numérica.
"""
import os
import sys


def _check_braces(src: str, path: str) -> tuple[int, int]:
    o, c = src.count("{"), src.count("}")
    assert o == c, f"Brace mismatch in {path}: open={o} close={c}"
    return o, c


def patch_prompt_cs(path: str) -> None:
    with open(path, "r", encoding="utf-8") as f:
        src = f.read()

    if "_lastChatDedupKey" in src:
        print(f"Already patched: {path}")
        return

    orig_o, orig_c = _check_braces(src, path)

    old_fn = """        private static void ShowChat(string msg)
        {
            try
            {
                if (MyAPIGateway.Utilities != null)
                {
                    string clean = (msg ?? "").Trim();
                    if (clean.StartsWith("SeAI:", StringComparison.OrdinalIgnoreCase))
                        clean = clean.Substring(5).Trim();
                    if (clean.Length > 0)
                        MyAPIGateway.Utilities.ShowMessage("SeAI", clean);
                }
            }
            catch { }
        }"""

    new_fn = """        private static readonly object _chatDedupLock = new object();
        private static string _lastChatDedupKey = "";
        private static DateTime _lastChatDedupUtc = DateTime.MinValue;

        private static void ShowChat(string msg, string sender = null)
        {
            try
            {
                if (MyAPIGateway.Utilities != null)
                {
                    string clean = (msg ?? "").Trim();
                    if (clean.StartsWith("SeAI:", StringComparison.OrdinalIgnoreCase))
                        clean = clean.Substring(5).Trim();
                    if (clean.Length == 0) return;

                    string shipName = string.IsNullOrWhiteSpace(sender) ? "SeAI" : sender.Trim();
                    string dedupKey = shipName + "|" + clean.ToLowerInvariant();
                    var now = DateTime.UtcNow;
                    lock (_chatDedupLock)
                    {
                        if (dedupKey == _lastChatDedupKey && (now - _lastChatDedupUtc).TotalSeconds < 2.5)
                            return;
                        _lastChatDedupKey = dedupKey;
                        _lastChatDedupUtc = now;
                    }

                    MyAPIGateway.Utilities.ShowMessage(shipName, clean);
                }
            }
            catch { }
        }"""

    assert src.count(old_fn) == 1, f"old_fn match count={src.count(old_fn)}"
    src = src.replace(old_fn, new_fn, 1)

    new_o, new_c = _check_braces(src, path)
    with open(path, "w", encoding="utf-8") as f:
        f.write(src)
    print(f"Patched OK: {path} (braces {orig_o}/{orig_c} -> {new_o}/{new_c})")


def patch_plugin_cs(path: str) -> None:
    with open(path, "r", encoding="utf-8") as f:
        src = f.read()

    if "ShowChat(result.text, result.targetGrid);" in src:
        print(f"Already patched: {path}")
        return

    orig_o, orig_c = _check_braces(src, path)

    old_deq = "                    if (!string.IsNullOrEmpty(result.text)) ShowChat(result.text);"
    new_deq = "                    if (!string.IsNullOrEmpty(result.text)) ShowChat(result.text, result.targetGrid);"
    assert src.count(old_deq) == 1, f"old_deq match count={src.count(old_deq)}"
    src = src.replace(old_deq, new_deq, 1)

    old_nogrid = 'ShowChat("No encontré ninguna grilla activa en rango, capitán.");'
    new_nogrid = 'ShowChat("No hay ninguna nave o base activa dentro del alcance.");'
    if src.count(old_nogrid) == 1:
        src = src.replace(old_nogrid, new_nogrid, 1)

    new_o, new_c = _check_braces(src, path)
    with open(path, "w", encoding="utf-8") as f:
        f.write(src)
    print(f"Patched OK: {path} (braces {orig_o}/{orig_c} -> {new_o}/{new_c})")


def patch_narrator_cs(path: str) -> None:
    with open(path, "r", encoding="utf-8") as f:
        src = f.read()

    if "estilo computadora de nave Star Trek" in src:
        print(f"Already patched: {path}")
        return

    orig_o, orig_c = _check_braces(src, path)

    old_prompt = (
        '            "Eres la IA táctica de a bordo de una nave/base en Space Engineers, con personalidad calma, analítica y precisa (estilo JARVIS). " +\n'
        '            "Responde siempre en español natural, directo y útil (1 a 4 frases). Dirígete al jugador como \'capitán\'. " +'
    )
    new_prompt = (
        '            "Eres la computadora de a bordo de una nave/base en Space Engineers (estilo computadora de nave Star Trek): serena, concisa, objetiva y natural. " +\n'
        '            "Responde siempre en español natural (1 a 3 frases), sin muletillas repetitivas como \'Afirmativo, capitán\' ni tono de log técnico. " +'
    )
    assert src.count(old_prompt) == 1, f"old_prompt match count={src.count(old_prompt)}"
    src = src.replace(old_prompt, new_prompt, 1)

    old_fb = '                return $"Afirmativo, capitán. {rawResults.Replace("Completado: ", "").Replace(" | Errores: ", ". Atención: ")}.";'
    new_fb = '                return $"{rawResults.Replace("Completado: ", "").Replace(" | Errores: ", ". Atención: ")}.";'
    if src.count(old_fb) == 1:
        src = src.replace(old_fb, new_fb, 1)

    old_chat_fb = '                return "Sistemas operativos, capitán, aunque mis módulos de comunicación presentan interferencias.";'
    new_chat_fb = '                return "Sistemas operativos, pero no fue posible generar una respuesta en este momento.";'
    if src.count(old_chat_fb) == 1:
        src = src.replace(old_chat_fb, new_chat_fb, 1)

    new_o, new_c = _check_braces(src, path)
    with open(path, "w", encoding="utf-8") as f:
        f.write(src)
    print(f"Patched OK: {path} (braces {orig_o}/{orig_c} -> {new_o}/{new_c})")


def patch_executor_cs(path: str) -> None:
    with open(path, "r", encoding="utf-8") as f:
        src = f.read()

    if "No se encontró la estructura objetivo." in src:
        print(f"Already patched: {path}")
        return

    orig_o, orig_c = _check_braces(src, path)

    old_quick = """                string quick = oks.Count == 1
                    ? $"Afirmativo, capitán. {oks[0]}."
                    : $"Afirmativo, capitán: {string.Join("; ", oks.Take(4))}{(oks.Count > 4 ? $" y {oks.Count - 4} más" : "")}.";"""
    new_quick = """                string quick = oks.Count == 1
                    ? $"{oks[0].TrimEnd('.')}."
                    : $"{string.Join(". ", oks.Take(4).Select(s => s.TrimEnd('.')))}{(oks.Count > 4 ? $" y {oks.Count - 4} operaciones más" : "")}.";"""
    assert src.count(old_quick) == 1, f"old_quick match count={src.count(old_quick)}"
    src = src.replace(old_quick, new_quick, 1)

    old_err = '_outputQueue.Enqueue(("Error al procesar la consulta, capitán.", null));'
    new_err = '_outputQueue.Enqueue(("No fue posible procesar la consulta.", null));'
    if src.count(old_err) == 1:
        src = src.replace(old_err, new_err, 1)

    old_grid = 'ShowChat("No se encontró la grid objetivo");'
    new_grid = 'ShowChat("No se encontró la estructura objetivo.");'
    assert src.count(old_grid) == 1, f"old_grid match count={src.count(old_grid)}"
    src = src.replace(old_grid, new_grid, 1)

    new_o, new_c = _check_braces(src, path)
    with open(path, "w", encoding="utf-8") as f:
        f.write(src)
    print(f"Patched OK: {path} (braces {orig_o}/{orig_c} -> {new_o}/{new_c})")


def patch_inventory_cs(path: str) -> None:
    with open(path, "r", encoding="utf-8") as f:
        src = f.read()

    if "Reservas de {gas} al" in src:
        print(f"Already patched: {path}")
        return

    orig_o, orig_c = _check_braces(src, path)

    old_gas = '            return $"{gas}: {pct:0}% de capacidad total{detail}";'
    new_gas = '            return $"Reservas de {gas} al {pct:0}% de capacidad{detail}.";'
    assert src.count(old_gas) == 1, f"old_gas match count={src.count(old_gas)}"
    src = src.replace(old_gas, new_gas, 1)

    old_inv = """            var sb = new StringBuilder();
            if (top.Count == 1)
            {
                var it = top[0].item;
                sb.Append($"{it.DisplayName}: {FormatAmount(it.TotalAmount)}");
                if (it.PerContainer.Count > 1)
                {
                    var topContainers = it.PerContainer.OrderByDescending(c => c.amount).Take(3);
                    sb.Append(" (");
                    sb.Append(string.Join(", ", topContainers.Select(c => $"{c.containerName}: {FormatAmount(c.amount)}")));
                    if (it.PerContainer.Count > 3) sb.Append($", +{it.PerContainer.Count - 3} más");
                    sb.Append(")");
                }
            }
            else
            {
                sb.Append("Encontré varios ítems: ");
                sb.Append(string.Join("; ", top.Select(t => $"{t.item.DisplayName}: {FormatAmount(t.item.TotalAmount)}")));
            }
            return sb.ToString();"""

    new_inv = """            var sb = new StringBuilder();
            if (top.Count == 1)
            {
                var it = top[0].item;
                sb.Append($"Hay {FormatAmount(it.TotalAmount)} de {it.DisplayName} disponibles");
                if (it.PerContainer.Count > 1)
                {
                    var topContainers = it.PerContainer.OrderByDescending(c => c.amount).Take(3);
                    sb.Append(", distribuidos en ");
                    sb.Append(string.Join(", ", topContainers.Select(c => $"{c.containerName} ({FormatAmount(c.amount)})")));
                    if (it.PerContainer.Count > 3) sb.Append($" y {it.PerContainer.Count - 3} contenedores más");
                }
                else if (it.PerContainer.Count == 1)
                {
                    sb.Append($" en {it.PerContainer[0].containerName}");
                }
                sb.Append(".");
            }
            else
            {
                sb.Append("En el inventario hay ");
                sb.Append(string.Join(", ", top.Select(t => $"{FormatAmount(t.item.TotalAmount)} de {t.item.DisplayName}")));
                sb.Append(".");
            }
            return sb.ToString();"""

    assert src.count(old_inv) == 1, f"old_inv match count={src.count(old_inv)}"
    src = src.replace(old_inv, new_inv, 1)

    new_o, new_c = _check_braces(src, path)
    with open(path, "w", encoding="utf-8") as f:
        f.write(src)
    print(f"Patched OK: {path} (braces {orig_o}/{orig_c} -> {new_o}/{new_c})")


if __name__ == "__main__":
    base = sys.argv[1] if len(sys.argv) > 1 else os.path.dirname(os.path.abspath(__file__))
    for name, fn in [
        ("Plugin.Prompt.cs", patch_prompt_cs),
        ("Plugin.cs", patch_plugin_cs),
        ("Plugin.Narrator.cs", patch_narrator_cs),
        ("Plugin.Executor.cs", patch_executor_cs),
        ("Plugin.Inventory.cs", patch_inventory_cs),
    ]:
        p = os.path.join(base, name)
        if not os.path.isfile(p):
            print(f"ERROR: no se encontró {p}", file=sys.stderr)
            sys.exit(1)
        fn(p)