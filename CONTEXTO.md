# Contexto del proyecto SE-IA

## 🎯 Objetivo

Plugin de cliente para **Space Engineers 1** (cargado con **Pulsar v2.4.3** en Linux/Arch) que integra un **LLM local** para controlar naves, bases y bloques mediante órdenes en lenguaje natural escritas en el chat del juego.

La inferencia corre **dentro del proceso del juego** usando **LLamaSharp 0.30.0** con un modelo **GGUF** (`qwen2.5-3b-instruct-q4_k_m.gguf`) acelerado por **Vulkan** (AMD/Intel) o **CUDA 12** (NVIDIA). El plugin se comunica con un **Bloque Programable (PB)** llamado `[AI_CTRL]` a través de su `CustomData`; el script del PB ejecuta las acciones sobre los bloques de la malla.

## 🏗️ Arquitectura
Chat del jugador ("ai <orden>")
│
▼
Plugin.cs (OnMessageEntered)
│ encola Order
▼
Update() en hilo principal
├─ TryAnswerLocalQuery (respuestas deterministas sin LLM: gas, inventario)
├─ BuildBlocksList (contexto filtrado por términos de búsqueda)
└─ Task.Run → PlanActions (inferencia LLM)
│
▼
ExecutePlan (hilo principal, thread-safe)
├─ ParseMultipleJsons → lista de acciones
├─ Valida contra la API del juego (FindBlockInGrid, ValidateInvoke)
├─ Acumula comandos simples
└─ SendBatchToPb → pb.CustomData = "CMD1;CMD2;..."
│
▼
Script del PB [AI_CTRL]
├─ Lee CustomData, procesa cada comando
├─ Ejecuta acciones (SetProperty, Invoke, ApplyAction)
└─ Escribe "RES|OK|...;OK|...;" en CustomData
│
▼
PollStateFromLastPb → FormatAndShowResponse → ShowChat

text

### Componentes clave

- **`Plugin.cs`**: orquesta el flujo. Escucha el chat, encola órdenes, lanza la inferencia en `Task.Run`, ejecuta los planes en el hilo principal. `ModelPath` y `DebugLog` son relativos al plugin.
- **`Plugin.Inference.cs`**: carga del modelo GGUF con LLamaSharp. `ConfigureLinuxVulkan()` con `setenv` de ICD. Carga `libllama.so`/`llama.dll` desde `runtimes/<rid>/native/{vulkan,cuda12}/`. `GenerateShort` con `StatelessExecutor`, `AntiPrompts`, greedy (`Temperature=0`), parada al cerrar JSON.
- **`Plugin.Planner.cs`**: prompt del Planner con tabla `Type→Action` ampliada. `PlanActions` con `maxNewTokens: 2500`.
- **`Plugin.Executor.cs`**: `ExecutePlan` valida y traduce las acciones JSON a comandos simples (`INVOKE|bloque|método`, `SET_PROP|bloque|prop|tipo|valor`, etc.), los envía al PB y recoge los resultados. `SendBatchToPb` sin rechazo de comandos compuestos. `FormatAndShowResponse` con tono de IA. `AnswerQuery` con `TryAnswerLocalQuery` primero.
- **`Plugin.Context.cs`**: `BuildBlocksList` con filtrado por términos de búsqueda y sinónimos; `GetCompactBlockState` con el estado de cada tipo de bloque.
- **`Plugin.Inventory.cs`**: consultas deterministas de inventario y gas (sin LLM). `TryAnswerLocalQuery` se llama antes del Planner.
- **`Plugin.Json.cs`**: parseo de JSON, normalización de propiedades por tipo de bloque, colores (nombres, hex, `rgb()`), clamping, `JsonToSimple`.
- **`Plugin.Prompt.cs`**: `MethodCatalog`, `SystemPrompt` legacy, `StopWords`, `ColorMap`, `Dbg`, `ShowChat`.
- **`Plugin.Router.cs`**: `Classify`, `FindTarget`, `ResolveGrid`, `IsInSuitRange`.
- **`Plugin.Alerts.cs`**: alertas proactivas (batería baja, H2 bajo, fuga de O2, contenedor lleno).
- **`Plugin.Narrator.cs`**: prompt del Narrator (no usado actualmente en el flujo principal; las respuestas usan plantillas de `FormatAndShowResponse`).

## ⚙️ Entorno

- **SO**: Arch Linux, .NET SDK 10.0.116, runtime 10.0.16 en `/usr/share/dotnet`.
- **Juego**: `/mnt/sdc2/SteamLibrary/steamapps/common/SpaceEngineers/`
- **Pulsar**: `/mnt/sdc2/.../SpaceEngineers/Pulsar/`, lanzado nativo (sin Proton) con:
/mnt/sdc2/.../Pulsar/Interim.bin %command%

text
- **Deploy del plugin**: `Pulsar/Legacy/Local/SeAiController/` (el flavor Interim cae a Legacy porque no existe carpeta `Interim`).
- **Logs**:
- Pulsar: `Pulsar/Legacy/info.log`
- Juego: `~/.config/SpaceEngineers/SpaceEngineers_*.log`
- Plugin: `<PluginDir>/seai_debug.log` (relativo al plugin)
- **GPU**: AMD Radeon RX 9060 XT (RADV GFX1200), Vulkan 1.4.370, Mesa 26.3.2-arch1.1.
- **Modelo**: `models/gguf/qwen2.5-3b-instruct-q4_k_m.gguf` (1.95 GB, Q4_K_M).

## 📁 Estructura relevante del repo
~/Programas/SE-IA/
├── ClientPlugin/
│ ├── Plugin.cs ← orquestación
│ ├── Plugin.Inference.cs ← LLamaSharp + Vulkan/CUDA
│ ├── Plugin.Planner.cs ← prompt del Planner
│ ├── Plugin.Executor.cs ← ExecutePlan + SendBatchToPb
│ ├── Plugin.Context.cs ← BuildBlocksList
│ ├── Plugin.Inventory.cs ← consultas deterministas de inventario/gas
│ ├── Plugin.Json.cs ← parseo/normalización JSON
│ ├── Plugin.Prompt.cs ← MethodCatalog, prompts, Dbg, ShowChat
│ ├── Plugin.Router.cs ← Classify, FindTarget, ResolveGrid
│ ├── Plugin.Alerts.cs ← alertas proactivas
│ ├── Plugin.Narrator.cs ← prompt del Narrator
│ ├── Plugin.Properties.cs ← (legacy) GetBlockProperties
│ ├── ClientPlugin.csproj ← RID, packages, deploy targets
│ ├── Config.cs ← template sin tocar
│ ├── Settings/ConfigStorage.cs ← necesita Plugin.Name (namespace ClientPlugin)
│ ├── Settings/SettingsGenerator.cs ← neutralizado (namespace incorrecto: SeAiController)
│ └── ...
├── models/
│ ├── gguf/qwen2.5-3b-instruct-q4_k_m.gguf ← modelo activo
│ ├── qwen2.5-1.5b/ ← legacy ONNX (no usado)
│ └── qwen2.5-3b/ ← legacy ONNX (no usado)
├── ProgramableBlock/script.cs ← script del PB [AI_CTRL]
├── Directory.Build.props ← template (NO tocar)
├── Directory.Build.props.user ← rutas locales
├── SeAiController.xml ← descriptor del plugin (Pulsar)
├── download_models.sh ← descarga modelo ONNX 1.5B (legacy)
├── launch_pulsar.sh ← lanzador con env vars (workaround viejo)
├── seai_debug.log ← log del plugin
└── ...

text

## 📝 Archivos modificados

| Archivo | Cambios |
|---|---|
| `ClientPlugin/Plugin.cs` | Reescrito. `Plugin : IPlugin` en `namespace ClientPlugin`. `Init` carga el modelo. `Update` con guards, `TryAnswerLocalQuery`, `PlanActions` en `Task.Run`, `ExecutePlan` en hilo principal, `PollStateFromLastPb`, `CheckGridAlerts`. `ModelPath` y `DebugLog` relativos al plugin. |
| `ClientPlugin/Plugin.Inference.cs` | Migrado de ONNX Runtime GenAI a **LLamaSharp 0.30.0**. Carga de `libllama.so`/`llama.dll` desde `runtimes/<rid>/native/{vulkan,cuda12}/`. `ConfigureLinuxVulkan()` con `setenv` de ICD. `ggml_backend_load_all_from_path` + `NativeLibraryConfig` con log callback. `GenerateShort` con `StatelessExecutor`, `AntiPrompts`, greedy (`Temperature=0`), parada al cerrar JSON. |
| `ClientPlugin/Plugin.Planner.cs` | Prompt del Planner con tabla `Type→Action` ampliada (pistones con `Velocity`, rotores con `Angle`/`Torque`, puertas, conectores, etc.). `PlanActions` con `maxNewTokens: 2500`. |
| `ClientPlugin/Plugin.Executor.cs` | `ExecutePlan` con manejo de `NONE`, `ANSWER`, `LIST_BLOCKS`, `INVOKE`, `SET_PROPERTY`, `GET_PROPERTY`, `LIST_PROPERTIES`, `THRUST`, `GYRO`, `STOP`, `LIGHTS`, `QUERY`, `ALERTS`, `REPORT_STATUS`, `REPORT_DAMAGE`. `SendBatchToPb` sin rechazo de comandos compuestos. `FormatAndShowResponse` con tono de IA. `AnswerQuery` con `TryAnswerLocalQuery` primero. |
| `ClientPlugin/Plugin.Context.cs` | `BuildBlocksList` con sinónimos ampliados, fallback solo si `searchTerms.Count == 0`, `GetCompactBlockState` para todos los tipos de bloque. `MaxRelevantBlocks = 250`. |
| `ClientPlugin/Plugin.Inventory.cs` | Nuevo. Sinónimos de ítems (componentes, munición, minerales, lingotes, herramientas, armas, bombonas). `TryAnswerGasQuery`, `TryAnswerInventoryQuery`, `GetInventoryAggregate` con caché de 5s, `AddPlayerInventory`. |
| `ClientPlugin/Plugin.Json.cs` | `NormalizePropertyName` reorganizado por tipo de bloque. `NormalizeColorValue` con nombres, hex y `rgb()`. `ClampPropertyValue` con rangos ampliados. `JsonToSimple`. |
| `ClientPlugin/Plugin.Prompt.cs` | `MethodCatalog` ampliado. `SystemPrompt` legacy. `ColorMap` con más colores. `Dbg`, `ShowChat`. |
| `ClientPlugin/Plugin.Router.cs` | `Classify`, `FindTarget`, `IsProtectedPb`, `ResolveGrid`, `Levenshtein`, `IsInSuitRange`. |
| `ClientPlugin/Plugin.Alerts.cs` | Alertas proactivas con cooldown. |
| `ClientPlugin/Plugin.Narrator.cs` | Prompt del Narrator (no usado en el flujo principal actual). |
| `ClientPlugin/Plugin.Properties.cs` | Legacy `GetBlockProperties` (no usado en el flujo principal; el PB usa `GetProperties`). |
| `ClientPlugin/ClientPlugin.csproj` | `RuntimeIdentifier=linux-x64`. `PackageReference`: `LLamaSharp 0.30.0`, `LLamaSharp.Backend.Vulkan 0.30.0`, `LLamaSharp.Backend.Cuda12 0.30.0`. Target `DeployPlugin` copia `LLamaSharp*.dll`, `runtimes/linux-x64/native/vulkan/*.so`, `runtimes/win-x64/native/vulkan/*.dll`, `runtimes/linux-x64/native/cuda12/*.so`, `runtimes/win-x64/native/cuda12/*.dll`, y `models/gguf/*.gguf`. |
| `SeAiController.xml` | Esquema `PluginData` con `xsi:type="GitHubPlugin"`. `FriendlyName`, `Author`, `Description`, `SourceDirectories`, `NuGetReferences` con `LLamaSharp`, `LLamaSharp.Backend.Vulkan`. **Pendiente**: actualizar a 0.30.0 y añadir `Cuda12`. |
| `Directory.Build.props.user` | `Bin64` y `Pulsar` con rutas locales. |
| `ClientPlugin/Settings/SettingsGenerator.cs` | Neutralizado. **Pendiente**: corregir namespace a `ClientPlugin`. |
| `ProgramableBlock/script.cs` | Script del PB `[AI_CTRL]`. Enfoque híbrido: `TrySetInterfaceProperty` + `TryGetInterfaceProperty` + fallback `GetProperty`/`ApplyAction`. Rotor con `RotateToAngle(MyRotationDirection, float, float)`. Puerta con `DoorStatus.Open || DoorStatus.Opening` en lugar de `door.Open`. |

## 🔧 Script del PB `[AI_CTRL]`

Bloque Programable renombrado a `[AI_CTRL]`. El editor del PB **envuelve automáticamente** el código en `public class Program : MyGridProgram`, así que el script **no debe incluir `using` ni `public class Program`** al principio; empieza directamente con campos y métodos.

El script:
- Lee `Me.CustomData`, procesa comandos separados por `;`, escribe `RES|...` al final.
- Comandos soportados: `STOP`, `LIGHTS`, `THRUST`, `GYRO`, `ACTIVATE`, `INVOKE`, `SET_PROP`, `GET_PROP`, `LIST_PROPS`.
- `InvokeOnSingleBlock`: switch para métodos específicos + fallback `block.GetActionWithName(method)` + `block.ApplyAction(method)`.
- `SetPropertyOnSingleBlock`: `TrySetInterfaceProperty` (interfaces específicas) + fallback genérico `block.GetProperty(propId)`.
- `HandleGetProperty`: `TryGetInterfaceProperty` + fallback `GetProperty`.
- `HandleListProps`: `GetProperties` y listado `Id(Type)`.
- Rotor: `Angle` se aplica con `rotor.RotateToAngle(dir, Math.Abs(a), 5f)`. `Torque` y `BrakingTorque` se asignan directamente.
- Puerta: `GET_PROP` de `Open` usa `DoorStatus.Open || DoorStatus.Opening`.

## ✅ Estado actual

- ✅ Pulsar carga el plugin.
- ✅ Modelo GGUF carga en **GPU AMD Radeon RX 9060 XT** vía Vulkan (`ggml_vulkan: Found 1 Vulkan devices`, `offloaded 37/37 layers to GPU`).
- ✅ Inferencia produce JSON válido.
- ✅ El PB responde `RES|OK|Grupo 'Focos NR1': Color = 0,1,0 (2/2 bloques)`.
- ✅ Juego no crashea.
- ⚠️ Pendiente: alinear `SeAiController.xml` a `LLamaSharp 0.30.0` + `Cuda12`.
- ⚠️ Pendiente: corregir namespace de `SettingsGenerator.cs` a `ClientPlugin`.
- ⚠️ Pendiente: portabilidad a otra PC Linux / Windows / NVIDIA (ya planteada en la conversación).
- ⚠️ Pendiente: limpiar restos de ONNX (`native/`, `native_rocm/`, `models/qwen2.5-1.5b/`, `models/qwen2.5-3b/`).
- ⚠️ Pendiente: actualizar `download_models.sh` para el GGUF (o documentar que el GGUF se descarga aparte).
- ⚠️ Pendiente: pruebas exhaustivas de todos los bloques (pistones, rotores, puertas, conectores, producción, inventario).
- ⚠️ Pendiente: `Narrator` no se usa en el flujo principal (las respuestas son plantillas fijas).

## 🚀 Próximos pasos

1. **Alinear `SeAiController.xml`** a `LLamaSharp 0.30.0` y añadir `LLamaSharp.Backend.Cuda12`.
2. **Corregir `SettingsGenerator.cs`**: namespace `ClientPlugin` o borrar el archivo.
3. **Limpiar restos ONNX**: borrar `ClientPlugin/native/`, `ClientPlugin/native_rocm/`, `models/qwen2.5-1.5b/`, `models/qwen2.5-3b/`.
4. **Actualizar `download_models.sh`** para descargar el GGUF de `qwen2.5-3b-instruct-q4_k_m.gguf` (o eliminar el script y documentar la descarga manual).
5. **Simplificar `launch_pulsar.sh`**: quitar `LD_LIBRARY_PATH` a `/usr/local/lib/llama-vulkan` (ya no es necesario con la portabilización).
6. **Probar en Windows**: compilar con `net48;net10.0`, verificar que `llama.dll` y las `.dll` de Vulkan/CUDA se copian al plugin.
7. **Probar en NVIDIA**: instalar `LLamaSharp.Backend.Cuda12`, verificar que `cuda12/` se despliega y que LLamaSharp elige CUDA sobre Vulkan.
8. **Producción e inventario**: añadir acciones `PRODUCE` y `MOVE_ITEMS` al Planner/Executor con `MyDefinitionId` y `IMyInventory.TransferItemTo`.
