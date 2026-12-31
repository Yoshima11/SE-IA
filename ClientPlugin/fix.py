#!/usr/bin/env python3
"""
upgrade_weld_batch_transfer.py
En Plugin.Executor.cs (ExecuteTransferCargo), cuando la nave carga materiales
desde la base (direction != "to_base") durante una misión de soldadura:
- Resuelve la grilla objetivo de soldadura (_mission.WeldTargetGridId, o el
  primer WELD_STEP pendiente en _mission.PendingStepJsons mapeado en _weldTargetMap,
  o otherGrid si hay un WELD_STEP pendiente y otherGrid tiene bloques sin terminar).
- Suma los componentes faltantes (slim.GetMissingComponents) de todos los bloques
  sin terminar de esa grilla y resta lo que la nave ya lleva en su inventario.
- Conserva primero el ítem pedido por el LLM (con al menos effectiveCount) y agrega
  también los demás componentes faltantes del lote, dejando que
  PullComponentsFromBaseToDrone recorte automáticamente al 85% de sustentación
  (o al espacio disponible en contenedores/soldadores).
- Si NO es una misión de soldadura, mantiene exactamente el comportamiento previo.
"""
import os
import sys

EXEC_PATH = "/home/eduardo/Programas/SE-IA/ClientPlugin/Plugin.Executor.cs"
if len(sys.argv) > 1:
    EXEC_PATH = sys.argv[1]

if not os.path.isfile(EXEC_PATH):
    print(f"ERROR: No existe el archivo: {EXEC_PATH}")
    sys.exit(1)

with open(EXEC_PATH, "r", encoding="utf-8") as f:
    src = f.read()

old_block = (
    "            // Respetar el count que pide el LLM. Si es 0 o negativo, usar 100 por defecto.\n"
    "            int effectiveCount = count > 0 ? count : 100;\n"
    "            var needed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [itemSubtype] = effectiveCount };\n"
    "            int movedTypes = PullComponentsFromBaseToDrone(srcGrid, dstGrid, needed);"
)

new_block = (
    "            // Respetar el count que pide el LLM. Si es 0 o negativo, usar 100 por defecto.\n"
    "            int effectiveCount = count > 0 ? count : 100;\n"
    "            var needed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [itemSubtype] = effectiveCount };\n"
    "\n"
    "            // En misiones de soldadura (carga base -> nave), ampliar el pedido al déficit\n"
    "            // agregado de los bloques sin terminar hasta el tope del 85% de sustentación.\n"
    "            if (direction != \"to_base\" && !string.Equals(itemSubtype, \"ALL\", StringComparison.OrdinalIgnoreCase))\n"
    "            {\n"
    "                MyCubeGrid batchTargetGrid = null;\n"
    "                if (_mission != null && _mission.WeldTargetGridId != 0)\n"
    "                    batchTargetGrid = MyEntities.GetEntityById(_mission.WeldTargetGridId) as MyCubeGrid;\n"
    "                bool hasPendingWeld = _mission != null && _mission.PendingStepJsons.Any(j => j != null && j.IndexOf(\"WELD_STEP\", StringComparison.OrdinalIgnoreCase) >= 0);\n"
    "                if (batchTargetGrid == null && hasPendingWeld)\n"
    "                {\n"
    "                    foreach (var stepJson in _mission.PendingStepJsons)\n"
    "                    {\n"
    "                        if (stepJson == null || stepJson.IndexOf(\"WELD_STEP\", StringComparison.OrdinalIgnoreCase) < 0) continue;\n"
    "                        string wTgt = (Extract(stepJson, \"target\") ?? \"\").Trim();\n"
    "                        int dIdx = wTgt.IndexOf(\" - \", StringComparison.Ordinal);\n"
    "                        if (dIdx > 0 && !_weldTargetMap.ContainsKey(wTgt)) wTgt = wTgt.Substring(0, dIdx).Trim();\n"
    "                        if (!string.IsNullOrEmpty(wTgt) && _weldTargetMap.TryGetValue(wTgt, out var wInfo))\n"
    "                        {\n"
    "                            batchTargetGrid = MyEntities.GetEntityById(wInfo.GridId) as MyCubeGrid;\n"
    "                            if (batchTargetGrid != null) break;\n"
    "                        }\n"
    "                    }\n"
    "                    if (batchTargetGrid == null && otherGrid.GetBlocks().Any(b => !b.IsFullIntegrity))\n"
    "                        batchTargetGrid = otherGrid;\n"
    "                }\n"
    "\n"
    "                if (batchTargetGrid != null)\n"
    "                {\n"
    "                    var batchMissing = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);\n"
    "                    var tmpMiss = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);\n"
    "                    int unfinishedBlocks = 0;\n"
    "                    foreach (var slim in batchTargetGrid.GetBlocks())\n"
    "                    {\n"
    "                        if (slim.IsFullIntegrity) continue;\n"
    "                        tmpMiss.Clear();\n"
    "                        slim.GetMissingComponents(tmpMiss);\n"
    "                        if (tmpMiss.Count == 0) continue;\n"
    "                        unfinishedBlocks++;\n"
    "                        foreach (var mkv in tmpMiss)\n"
    "                        {\n"
    "                            if (batchMissing.TryGetValue(mkv.Key, out int curNeed))\n"
    "                                batchMissing[mkv.Key] = curNeed + mkv.Value;\n"
    "                            else\n"
    "                                batchMissing[mkv.Key] = mkv.Value;\n"
    "                        }\n"
    "                    }\n"
    "\n"
    "                    if (batchMissing.Count > 0)\n"
    "                    {\n"
    "                        var shipInv = GetInventoryAggregate(droneGrid);\n"
    "                        int addedTypes = 0;\n"
    "                        int origReq = effectiveCount;\n"
    "                        foreach (var mkv in batchMissing)\n"
    "                        {\n"
    "                            double onShip = shipInv.TryGetValue($\"MyObjectBuilder_Component/{mkv.Key}\", out var en) ? en.TotalAmount : 0;\n"
    "                            int deficit = mkv.Value - (int)Math.Floor(onShip);\n"
    "                            if (deficit <= 0) continue;\n"
    "                            if (needed.TryGetValue(mkv.Key, out int existing))\n"
    "                            {\n"
    "                                if (deficit > existing)\n"
    "                                {\n"
    "                                    needed[mkv.Key] = deficit;\n"
    "                                    if (string.Equals(mkv.Key, itemSubtype, StringComparison.OrdinalIgnoreCase))\n"
    "                                        effectiveCount = deficit;\n"
    "                                }\n"
    "                            }\n"
    "                            else\n"
    "                            {\n"
    "                                needed[mkv.Key] = deficit;\n"
    "                                addedTypes++;\n"
    "                            }\n"
    "                        }\n"
    "                        Dbg($\"[transfer] Lote soldadura '{batchTargetGrid.DisplayName}' ({unfinishedBlocks} bloques): {itemSubtype} {origReq}->{effectiveCount}, +{addedTypes} tipos extra (tope 85% sustentación).\");\n"
    "                    }\n"
    "                }\n"
    "            }\n"
    "\n"
    "            int movedTypes = PullComponentsFromBaseToDrone(srcGrid, dstGrid, needed);"
)

cnt = src.count(old_block)
if cnt != 1:
    print(f"ERROR: Se esperaba 1 coincidencia del bloque TRANSFER en {EXEC_PATH}, se encontraron {cnt}.")
    sys.exit(1)

updated = src.replace(old_block, new_block, 1)
if updated.count("{") != updated.count("}"):
    print(f"ERROR: Desbalance de llaves tras el parche ({{={updated.count('{')}, }}={updated.count('}')}).")
    sys.exit(1)

with open(EXEC_PATH, "w", encoding="utf-8") as f:
    f.write(updated)

print(f"OK: Carga por lote de soldadura aplicada en {EXEC_PATH} (llaves: {updated.count('{')}).")