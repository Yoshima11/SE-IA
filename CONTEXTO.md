# Contexto del proyecto SE-IA

## 🎯 Objetivo

Plugin de cliente para **Space Engineers 1** (cargado con **Pulsar v2.4.3** en Linux/Arch) que integra un **LLM local** (`Qwen3-8B-Q4_K_M.gguf`) como agente autónomo y conversacional para controlar naves, bases, producción, inventario, soldadura/molienda, seguimiento y navegación mediante lenguaje natural en el chat del juego.

La inferencia corre **dentro del proceso del juego** usando **LLamaSharp 0.30.0** acelerado por **Vulkan** (AMD/Intel) o **CUDA 12** (NVIDIA), con modo `/no_think` en el Planner para respuestas JSON inmediatas, parada temprana (`IsJsonComplete`) y filtro automático `<think>...</think>`.

El plugin ejecuta directamente toda la **física de vuelo, navegación LiDAR, acoplamiento, seguimiento y logística en C# a 60 Hz (`Plugin.NativeAi.cs` / `Plugin.Agent.cs`)**, dejando el **Bloque Programable (PB)** `[AI_CTRL]` únicamente para el control de bloques, propiedades, producción e inventarios internos.

---

## 🏗️ Arquitectura Actual

```text
Chat del jugador ("ia <orden>" o "ai <orden>")
│
▼
Plugin.cs (OnMessageEntered)
├─ Comandos directos: "nueva charla" / "reset", "cancela secuencia", "ayuda"
├─ TryStartLearnedSequence (ejecución instantánea de macros guardadas en disco)
├─ TryAnswerLocalQuery (respuestas deterministas sin LLM: gas, inventario, bloques)
├─ BuildBlocksList (GridSummary + bloques con rangos + GPS/Antenas/Balizas en rango + Entidades rastreables + Soldadura/Molienda)
└─ Task.Run → PlanActions (inferencia LLM Qwen3-8B /no_think, ContextSize = 16000)
     │
     ▼
Bucle ReAct Multi-Paso (ActiveMission en Plugin.Agent.cs)
├─ Inspección autónoma: INSPECT_BLOCK (incluyendo códigos W1, W2...) e INSPECT_INVENTORY
├─ Cadenas FIFO secuenciales: PendingStepJsons (ej. NAVIGATE → DOCK → TRANSFER → WELD_STEP)
└─ Replanificación automática si falta material, carga llena o cambia el entorno
     │
     ▼
ExecutePlan / ExecuteSinglePlanStep (Plugin.Executor.cs, hilo principal 60 Hz)
├─ Piloto Automático Nativo a 60 Hz (Plugin.NativeAi.cs):
│   ├─ NAVIGATE / PATROL (rutas topográficas planetarias + JumpDrive automático en espacio >= 5 km)
│   ├─ MOVE_REL (perfil parabólico hasta 100 m/s según masa y empuje real por eje)
│   ├─ LEVEL (nivelado horizontal permanente respecto a la gravedad)
│   ├─ LAND (descenso parabólico según relación empuje/peso + anclaje de trenes)
│   ├─ DOCK / DOCK_SERVO (3 etapas, selección inteligente de conector, corte magnético al cambiar de conector, rodeo por encima y sincronización con naves en movimiento)
│   ├─ WORK_HOVER (posicionamiento 3D de soldadores/amoladoras con límite de cabeceo ±42° en planeta)
│   └─ FOLLOW_ENTITY (seguimiento en tiempo real de jugador o naves E1, E2... a distancia y altitud configurables)
├─ Escudo LiDAR 3D Multi-Borde (ComputeSafeVelocity60Hz):
│   ├─ Frenado direccional exacto según masa, potencia de propulsores y gravedad en cada eje (hasta 5 km)
│   ├─ Cono multi-rayo desde los bordes del casco (cámaras Raycast + respaldo físico + bloques salientes/torretas)
│   ├─ Soporte subterráneo/túneles (detecta si está bajo la cota planetaria y mide contra el piso excavado)
│   └─ Limitador automático de velocidad en espacios reducidos (< 15 m alrededor del casco)
├─ Logística y Trabajo Autónomo:
│   ├─ WELD_STEP / GRIND_STEP (prioriza bloques con materiales ya en bodega, recarga automática en conector respetando límite del 85% de sustentación)
│   └─ TRANSFER / DEPOSIT_ALL / TAKE_ITEMS (transferencia nave ↔ base y nave ↔ traje)
├─ Bloques, Producción e IA de Combate:
│   ├─ AI_MODE (combate ofensivo/defensivo nativo con bloques AI Flight + AI Offensive/Defensive)
│   └─ SendBatchToPb → pb.CustomData = "CMD1;CMD2;..." (INVOKE, SET_PROP, PRODUCE, DISASSEMBLE, CLEAR_QUEUE, MOVE, STOP)
Usa el código con precaución.

🧩 Componentes Clave


📁 Estructura del proyecto

text
~/Programas/SE-IA/
├── ClientPlugin/
│   ├── Plugin.cs                   ← Orquestación principal, chat, cola de órdenes, Update() a 60 Hz, secuencias y alertas
│   ├── Plugin.NativeAi.cs          ← Piloto automático servo PID 60 Hz, LiDAR multi-borde, JumpDrive, DOCK_SERVO, WORK_HOVER y FOLLOW
│   ├── Plugin.Agent.cs             ← Misiones multi-paso (ActiveMission), bucle ReAct, soldadura/molienda autónoma e inspección
│   ├── Plugin.Inference.cs         ← Carga del GGUF con LLamaSharp 0.30.0 (Vulkan/CUDA, ContextSize = 16000), /no_think y StripThinkBlocks
│   ├── Plugin.Planner.cs           ← PlannerSystemPrompt con 16 herramientas atómicas, códigos cortos (B1, W1, E1) y reglas tácticas
│   ├── Plugin.Executor.cs          ← ExecutePlan, DynamicSequence, DOCK 6 ejes, TRANSFER con límite de peso, búsqueda difusa y aprendizaje
│   ├── Plugin.Context.cs           ← BuildBlocksList, señales dentro de radio real (Radius), GPS global, entidades E1..En y telemetría
│   ├── Plugin.Context.Helpers.cs   ← Construcción de contexto de navegación, conectores acoplables y objetivos soldables (W1..Wn)
│   ├── Plugin.Inventory.cs         ← Consultas deterministas sin LLM (gas, inventario) y caché de inventarios
│   ├── Plugin.Json.cs              ← Parseo robusto de arrays JSON, normalización de propiedades/colores y clamping
│   ├── Plugin.Prompt.cs            ← MethodCatalog, StopWords, ColorMap, utilidades Dbg y ShowChat
│   ├── Plugin.Router.cs            ← Resolución de grilla/PB objetivo, rango de traje y filtros
│   ├── Plugin.Alerts.cs            ← Alertas proactivas con cooldown (batería, H2, fugas de O2, carga llena)
│   ├── Plugin.Narrator.cs          ← Narración conversacional de resultados/errores y modo asesor táctico CHAT
│   └── ClientPlugin.csproj         ← RID, paquetes NuGet LLamaSharp + Vulkan/CUDA12 y despliegue automático a Pulsar
├── ProgramableBlock/
│   └── script.cs                   ← Script del PB [AI_CTRL]: ejecución rápida de bloques, propiedades, ensambladores e inventarios internos
├── models/
│   └── gguf/
│       └── Qwen3-8B-Q4_K_M.gguf    ← Modelo activo (~5.0 GB VRAM, desplegado en Pulsar/.../models/gguf/)
├── SeAiController.xml              ← Descriptor del plugin para Pulsar
├── CONTEXT.md                      ← Documentación viva de arquitectura y estado del proyecto
└── (Archivos generados en runtime dentro de Pulsar/Legacy/Local/SeAiController/):
    ├── seai_debug.log              ← Log detallado de contexto, inferencia, LiDAR/Pilot60Hz, comandos y respuestas
    ├── learned_sequences.json      ← Macros personalizadas guardadas con SAVE_SEQUENCE
    ├── learned_targets.json        ← Alias de bloques/grupos aprendidos automáticamente
    └── learned_blueprints.json     ← Mapeos de nombres en español a planos de fabricación aprendidos
Usa el código con precaución.

⚙️ Entorno y Despliegue

• SO: Arch Linux, .NET SDK 10.0.116, runtime 10.0.16 (/usr/share/dotnet).
• Juego y Pulsar: /mnt/sdc2/SteamLibrary/steamapps/common/SpaceEngineers/Pulsar/ (Interim.bin %command%).
• Deploy del plugin: Pulsar/Legacy/Local/SeAiController/ (automático al compilar con dotnet build).
• Modelo activo: Qwen3-8B-Q4_K_M.gguf (ContextSize = 16000, GpuLayerCount = 99, FlashAttention = true vía Vulkan).

📡 Protocolo PB [AI_CTRL] y Comandos Rápidos

• Comandos enviados a Me.CustomData (para control interno de bloques, fábrica e inventario):
	• Bloques: INVOKE|nombre|método, INVOKE_ID|id|método, SET_PROP|nombre|prop|tipo|val, SET_PROP_ID|id|prop|tipo|val, STOP
	• Producción e inventario: PRODUCE|bloque|blueprint|cant, DISASSEMBLE|bloque|blueprint|cant, CLEAR_QUEUE|bloque|filtro, MOVE|origen|destino|item|cant
• Atajos directos en chat (sin inferencia LLM):
	• ia nueva charla / ia reset — reinicia memoria de conversación, misión activa y secuencias.
	• ia cancela secuencia — aborta cualquier secuencia dinámica activa.
	• <frase disparadora> — lanza cualquier macro guardada en learned_sequences.json.

✅ Estado Actual

• ✅ Inferencia y agente ReAct multi-paso: Qwen3-8B-Q4_K_M.gguf corriendo en GPU Vulkan con /no_think, ContextSize = 16000, inspección dinámica (INSPECT_BLOCK / INSPECT_INVENTORY) y encadenamiento FIFO de tareas (PendingStepJsons).
• ✅ Piloto automático nativo 60 Hz y LiDAR 3D:
	• Navegación planetaria y espacial con Motor de Salto (JumpDrive) automático a >= 5 km en el espacio, filtrado de antenas/balizas por su Radius real y soporte para GPS a cualquier distancia.
	• Desplazamiento relativo (MOVE_REL) con perfil parabólico hasta 100 m/s, aterrizaje (LAND) con anclaje de trenes, nivelado (LEVEL) y seguimiento en tiempo real (FOLLOW -> E1, E2...).
	• Acoplamiento universal (DOCK_SERVO) con selección inteligente de conector, corte magnético al cambiar de conector, rodeo de estructuras y sincronización con naves en movimiento.
	• Escudo LiDAR multi-borde con frenado direccional según masa y potencia, detección de torretas/pilares, soporte para túneles subterráneos y control de velocidad en espacios reducidos.
• ✅ Trabajo autónomo y logística: Soldadura (WELD_STEP) y molienda (GRIND_STEP) bloque a bloque con priorización por materiales en bodega, recarga automática en conector respetando el 85 % de sustentación y transferencia nave ↔ base ↔ jugador.
• ⚠️ Próximos pasos / Ajustes pendientes:
	• Afinar el posicionamiento final de soldadura (WORK_HOVER) sobre bloques planos a ras de suelo cuando la nave tiene soldadores frontales fijos.
	• Pruebas de validación en espacio profundo (saltos largos con JumpDrive y acoplamiento en gravedad cero).
