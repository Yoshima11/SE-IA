# Contexto del proyecto SE-IA

## 🎯 Objetivo

Plugin de cliente para **Space Engineers 1** (cargado con **Pulsar v2.4.3** en Linux/Arch) que integra un **LLM local** (`Qwen3-8B-Q4_K_M.gguf`) como agente MCP/conversacional para controlar naves, bases, producción, inventario y navegación mediante lenguaje natural escrito en el chat del juego.

La inferencia corre **dentro del proceso del juego** usando **LLamaSharp 0.30.0** acelerado por **Vulkan** (AMD/Intel) o **CUDA 12** (NVIDIA), con modo `/no_think` en el Planner para respuestas JSON inmediatas y filtro automático `<think>...</think>`. El plugin se comunica con el **Bloque Programable (PB)** `[AI_CTRL]` a través de `CustomData`.

---

## 🏗️ Arquitectura Actual

```text
Chat del jugador ("ia <orden>")
│
▼
Plugin.cs (OnMessageEntered)
├─ Comandos directos: "nueva charla" / "reset", "cancela secuencia", "ayuda"
├─ TryStartLearnedSequence (ejecución instantánea de macros guardadas en disco)
├─ TryAnswerLocalQuery (respuestas deterministas sin LLM: gas, inventario, bloques)
├─ BuildBlocksList (GridSummary con Alt/AutoMode + bloques con rangos min..max + GPS/Antenas/Balizas)
└─ Task.Run → PlanActions (inferencia LLM Qwen3-8B /no_think)
     │
     ▼
Bucle ReAct (hasta 2 pasos INSPECT_BLOCK / INSPECT_INVENTORY si faltan datos)
     │
     ▼
ExecutePlan / ExecuteSinglePlanStep (hilo principal, thread-safe)
├─ DynamicSequence (pasos secuenciales con WAIT, repeat, interval y SAVE_SEQUENCE)
├─ Acciones de vuelo y navegación (NAVIGATE, SET_NAV, MOVE_REL, THRUST, LEVEL, LAND, DOCK, STOP)
├─ Acciones de bloques, producción e inventario (DO, SET, PRODUCE, DISASSEMBLE, MOVE_ITEMS, DEPOSIT_ALL, TAKE_ITEMS)
├─ Asesor táctico conversacional (CHAT con telemetría completa de energía, carga útil y recetas)
└─ SendBatchToPb → pb.CustomData = "CMD1;CMD2;..."
     │
     ▼
Script del PB [AI_CTRL] (ProgramableBlock/script.cs)
├─ Frecuencia dinámica: Update1 (60 Hz) en maniobras activas / Update10 en reposo
├─ Control físico basado en masa real (PhysicalMass), gravedad y empuje efectivo (MaxEffectiveThrust)
├─ Escudo anticolisión activo (cámaras Raycast 5 rayos + sensores configurados automáticamente)
└─ Escribe "RES|OK|...;WARN|...;ERR|...;" en CustomData
     │
     ▼
PollStateFromLastPb → Actualiza _currentAutoMode → FormatAndShowResponse → ShowChat
Usa el código con precaución.
```

🧩 Componentes Clave

## 📁 Estructura del proyecto

```text
~/Programas/SE-IA/
├── ClientPlugin/
│   ├── Plugin.cs                   ← Orquestación principal, chat, cola de órdenes, Update(), secuencias y alertas
│   ├── Plugin.Inference.cs         ← Carga del GGUF con LLamaSharp 0.30.0 (Vulkan/CUDA), /no_think y StripThinkBlocks
│   ├── Plugin.Planner.cs           ← Prompt del Planner (códigos cortos, Alt/AutoMode, vuelo, macros, ReAct, CHAT)
│   ├── Plugin.Executor.cs          ← ExecutePlan, DynamicSequence, DOCK 6 ejes, búsqueda difusa, aprendizaje y PollState
│   ├── Plugin.Context.cs           ← BuildBlocksList, GridSummary (Alt/AutoMode), BuildTacticalTelemetry y Waypoints GPS
│   ├── Plugin.Inventory.cs         ← Consultas deterministas de inventario y gas sin LLM, caché de inventario
│   ├── Plugin.Json.cs              ← Parseo robusto de arrays JSON, normalización de propiedades/colores y clamping
│   ├── Plugin.Prompt.cs            ← MethodCatalog, StopWords, ColorMap, utilidades Dbg y ShowChat
│   ├── Plugin.Router.cs            ← Resolución de grilla/PB objetivo, rango de traje, Levenshtein y filtros
│   ├── Plugin.Alerts.cs            ← Alertas proactivas con cooldown (batería, H2, fugas de O2, carga llena)
│   ├── Plugin.Narrator.cs          ← Narración conversacional de resultados/errores y modo asesor táctico CHAT
│   ├── ClientPlugin.csproj         ← RID, paquetes NuGet LLamaSharp + Vulkan/CUDA12 y target de despliegue a Pulsar
│   ├── Config.cs                   ← Plantilla base de configuración
│   └── Settings/
│       ├── ConfigStorage.cs        ← Persistencia de configuración del plugin
│       └── SettingsGenerator.cs    ← (Pendiente: alinear namespace a ClientPlugin o eliminar)
├── ProgramableBlock/
│   └── script.cs                   ← Script del PB [AI_CTRL]: control de bloques, física de vuelo, LAND, DOCK y anticolisión
├── models/
│   └── gguf/
│       └── Qwen3-8B-Q4_K_M.gguf    ← Modelo activo (~5.0 GB VRAM, desplegado en Pulsar/.../models/gguf/)
├── SeAiController.xml              ← Descriptor del plugin para Pulsar (pendiente alinear a LLamaSharp 0.30.0)
├── Directory.Build.props           ← Plantilla de rutas de compilación (NO tocar)
├── Directory.Build.props.user      ← Rutas locales a Bin64 de Space Engineers y carpeta de Pulsar
├── CONTEXT.md                      ← Documentación viva de arquitectura y estado del proyecto
└── (Archivos generados en runtime dentro de Pulsar/Legacy/Local/SeAiController/):
    ├── seai_debug.log              ← Log detallado de contexto, inferencia, comandos enviados y respuestas RES
    ├── learned_sequences.json      ← Macros personalizadas guardadas con SAVE_SEQUENCE
    ├── learned_targets.json        ← Alias de bloques/grupos aprendidos automáticamente
    └── learned_blueprints.json     ← Mapeos de nombres en español a planos de fabricación aprendidos
```

• Plugin.cs: Orquestación principal, cola de entrada/salida, Update() con PollStateFromLastPb(), ProcessActiveSequences(), ProcessScheduledActions(), CheckGridAlerts() y persistencia de historial por grilla (EnsureChatHistoryValid).
• Plugin.Inference.cs: Carga de Qwen3-8B-Q4_K_M.gguf con LLamaSharp 0.30.0 (ContextSize = 8192, GpuLayerCount = 99, FlashAttention = true). ConfigureLinuxVulkan() con detección automática de ICD. GenerateShortAsync (greedy, parada temprana con IsJsonComplete + StripThinkBlocks) y GenerateConversationalAsync (CHAT táctico y narración de errores).
• Plugin.Planner.cs: PlannerSystemPrompt v3 con códigos cortos (L1, P2, C1...), telemetría GridSummary (Alt, AutoMode, Mass, Spd, Grav), rangos (min..max) y soporte de NAVIGATE, SET_NAV, MOVE_REL, LEVEL, LAND, DOCK, WAIT, SAVE_SEQUENCE, INSPECT_BLOCK, INSPECT_INVENTORY y CHAT.
• Plugin.Executor.cs:
	• ExecutePlan & ExecuteSinglePlanStep: Ejecución de planes simples, diferidos (delay) y secuencias dinámicas (DynamicSequence + learned_sequences.json).
	• FindNearestDockableConnector: Busca conectores libres aliados/neutrales compatibles geométricamente con la posición del conector de la nave (6 caras: frente, atrás, lados, arriba, abajo) manteniendo cabina horizontal en gravedad.
	• Búsqueda difusa con aprendizaje persistente (learned_targets.json, learned_blueprints.json).
	• Sincronización de _currentAutoMode con las respuestas del PB.
• Plugin.Context.cs:
	• BuildBlocksList: Filtra bloques por relevancia/sinónimos, oculta subgrillas acopladas por conector, muestra rangos (min..max) e inventarios In/Out.
	• BuildGridSummary: Incluye Bat, Pow, H2, O2, Dmg, Mass, Spd, Grav, Alt (elevación sobre superficie planetaria) y AutoMode.
	• BuildNavigationContext: Expone marcadores GPS del jugador, balizas y antenas activas (hasta 50 km) con etiqueta de relación (Aliada, Neutral, Hostil).
	• BuildTacticalTelemetry: Calcula autonomía de baterías en horas/minutos, carga útil restante en toneladas antes de sobrecarga (Sustentación), estado de producción, defensa e inventario agregado.
• Plugin.Inventory.cs: Consultas deterministas rápidas (TryAnswerGasQuery, TryAnswerInventoryQuery) y agregación de inventario con caché.
• Plugin.Json.cs: Parseo robusto de arrays JSON, normalización de propiedades, colores (nombres, hex, rgb()), clamping por rango.
• Plugin.Prompt.cs & Plugin.Router.cs & Plugin.Alerts.cs: MethodCatalog, enrutamiento de grillas/PB, rango de traje y alertas proactivas.
• ProgramableBlock/script.cs: Script del PB [AI_CTRL].
	• Vuelo y navegación (UpdatePrecisionAutopilot):
		• NAVIGATE_PLANET: Seguimiento de relieve en planetas manteniendo _navCruiseAltitude (500 m por defecto) sobre el suelo, anticipación frontal de montañas a 250 m con cámaras, límite _navMaxSpeed configurable y parada limpia por distancia horizontal (horizDist <= arrivalRadius).
		• NAVIGATE: Piloto automático espacial con IMyRemoteControl (SetCollisionAvoidance(true)) y corte limpio en radio de llegada.
		• MOVE_REL: Desplazamientos exactos en metros (up, down, forward, backward, left, right) con perfil trapezoidal y frenado automático.
		• LEVEL: Nivelación rápida respecto al horizonte/gravedad con controlador PD en giroscopios y liberación automática al terminar.
		• LAND: Aterrizaje de precisión horizontal en planetas (máxima sustentación) y alineación 3D por normal de superficie en asteroides/gravedad cero, activando AutoLock y g.Lock() en trenes/placas magnéticas.
		• DOCK: Acoplamiento automático en 2 fases (aproximación a 14 m + inserción a 0.35 m) soportando conectores en cualquiera de las 6 caras de la nave y de la estructura destino.
	• Física y seguridad: ApplyPhysicsForceControl calcula Newtons reales ($F = m \cdot (a - g)$) con PhysicalMass y MaxEffectiveThrust, emite alerta WARN de sobrepeso al superar el 98 % de sustentación vertical, y CheckObstacleInDirection escanea con abanico de 5 rayos por cámara + sensores.

⚙️ Entorno y Despliegue

• SO: Arch Linux, .NET SDK 10.0.116, runtime 10.0.16 (/usr/share/dotnet).
• Juego y Pulsar: /mnt/sdc2/SteamLibrary/steamapps/common/SpaceEngineers/Pulsar/ (Interim.bin %command%).
• Deploy del plugin: Pulsar/Legacy/Local/SeAiController/
• Modelo activo: Pulsar/Legacy/Local/SeAiController/models/gguf/Qwen3-8B-Q4_K_M.gguf (~5.0 GB VRAM, 37/37 capas en GPU AMD Radeon RX 9060 XT vía Vulkan).
• Logs:
	• Plugin: <PluginDir>/seai_debug.log
	• Pulsar: Pulsar/Legacy/info.log
	• Juego: ~/.config/SpaceEngineers/SpaceEngineers_*.log

## 📡 Protocolo PB `[AI_CTRL]` y Comandos Rápidos

- **Comandos enviados a `Me.CustomData`** (separados por `;`):
  - **Bloques:** `INVOKE|nombre|método`, `INVOKE_ID|id|método`, `SET_PROP|nombre|prop|tipo|val`, `SET_PROP_ID|id|prop|tipo|val`, `GET_PROP|nombre|prop`, `GET_PROP_ID|id|prop`, `LIST_PROPS|nombre`, `LIST_PROPS_ID|id`, `ACTIVATE|nombre`, `ACTIVATE_ID|id`, `LIGHTS|true|false`
  - **Producción e inventario:** `PRODUCE|bloque|blueprint|cant`, `DISASSEMBLE|bloque|blueprint|cant`, `CLEAR_QUEUE|bloque|filtro`, `MOVE|origen|destino|item|cant`
  - **Vuelo y navegación:** `NAVIGATE|nombre|x|y|z|vel|margen|altitud`, `SET_NAV|vel|altitud`, `MOVE_REL|eje|metros`, `THRUST|eje|valor`, `GYRO|pitch|yaw|roll`, `LEVEL`, `LAND`, `DOCK|nombre|px|py|pz|fx|fy|fz|ux|uy|uz|gridId`, `STOP`
- **Respuestas leídas desde `Me.CustomData`:** `RES|OK|...;WARN|...;ERR|...;`
- **Atajos directos en chat (sin inferencia LLM):**
  - `ia nueva charla` / `ia reset` — reinicia memoria de conversación y secuencias.
  - `ia cancela secuencia` — aborta cualquier secuencia dinámica activa.
  - `<frase disparadora>` — lanza cualquier macro guardada en `learned_sequences.json`.

✅ Estado Actual

• ✅ Inferencia y agente MCP: Qwen3-8B-Q4_K_M.gguf corriendo en GPU Vulkan con /no_think, bucle ReAct de inspección y memoria conversacional/aprendida en disco.
• ✅ Control total de bloques e industria: Luces, puertas, pistones, rotores, conectores, trenes, armas, ensambladores (PRODUCE/DISASSEMBLE/CLEAR_QUEUE) y transferencia de ítems.
• ✅ Secuencias dinámicas: Ejecución paso a paso con WAIT, ciclos repeat y guardado de macros personalizadas (learned_sequences.json).
• ✅ Vuelo autónomo y navegación: Vuelo planetario con seguimiento de terreno, navegación a GPS/balizas/antenas con margen de parada, desplazamientos relativos exactos, nivelación al horizonte, aterrizaje seguro, acoplamiento en 6 ejes, escudo anticolisión (cámaras + sensores) y alertas de sobrepeso.
• ⚠️ Pendiente (opcional / mantenimiento):
	• Alinear SeAiController.xml a LLamaSharp 0.30.0 + LLamaSharp.Backend.Cuda12.
	• Corregir namespace de ClientPlugin/Settings/SettingsGenerator.cs a ClientPlugin (o eliminar si no se usa).
	• Limpiar carpetas legacy de ONNX (ClientPlugin/native/, ClientPlugin/native_rocm/, models/qwen2.5-*).
	• Pruebas de validación final con Qwen3-8B-Q4_K_M.gguf en vuelo planetario, DOCK y LAND.
