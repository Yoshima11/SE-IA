from pathlib import Path

agent_path = Path.home() / "Programas/SE-IA/ClientPlugin/Plugin.Agent.cs"
src = agent_path.read_text(encoding="utf-8")

old = "                var (_, droneGrid) = FindTarget(_mission.TargetGridName, silent: true);"
new = "                var droneGrid = MyEntities.GetEntityById(_mission.TargetGridId) as MyCubeGrid;"

count = src.count(old)
if count != 2:
    raise SystemExit(f"ERROR: se esperaban 2 coincidencias, se encontraron {count}")

updated = src.replace(old, new)
if updated.count("{") != updated.count("}"):
    raise SystemExit("ERROR: llaves desbalanceadas en Plugin.Agent.cs")

agent_path.write_text(updated, encoding="utf-8")
print(f"OK: Plugin.Agent.cs actualizado ({count} búsquedas pasadas a EntityId).")