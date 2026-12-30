# ADR-0004: Runtime único .NET C# con WASAPI Process Loopback nativo

- **Estado:** Aceptada
- **Fecha:** 2026-12-30
- **Tipología:** architecture

## Contexto
El copiloto debe ejecutarse tanto en portátiles corporativos Windows 10/11 (AMD Ryzen 5 PRO) como en escritorios Linux (PipeWire/PulseAudio) sin instalaciones frágiles de entornos virtuales, toolchains C++ locales ni wrappers nativos de terceros que puedan romperse al cambiar de versión del sistema. Además, el backend requiere concurrencia real para captura dual de audio, VAD ONNX, WebSockets en vivo y streaming SSE de respuestas LLM, junto con un cierre limpio inmediato ante Ctrl+C / SIGTERM.

## Decisión
Construir toda la aplicación en **un único runtime .NET C#** (ASP.NET Core Minimal APIs + `System.Threading.Channels` + `Microsoft.Data.Sqlite` + `Microsoft.ML.OnnxRuntime`), empaquetable como ejecutable `TeamsCopilot` (`TeamsCopilot.exe` en Windows):
- **Windows:** invocación directa vía P/Invoke y COM de **WASAPI Process Loopback** (`ActivateAudioInterfaceAsync` con `VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK` y `PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE`) para el canal `Otros` y WinMM `waveIn*` para el micrófono (`Yo`), protegidos con `OperatingSystem.IsWindows()`.
- **Linux:** captura de proceso/monitor y micrófono mediante `pw-record` / `parec` protegida con `OperatingSystem.IsLinux()`.
- **Servidor y UI:** Kestrel sirve los endpoints REST, WebSockets `/ws`, SSE `/api/copilot/action` y los ficheros estáticos de `wwwroot/` sin procesos puente adicionales.

## Alternativas consideradas
- **Runtimes interpretados con entornos virtuales y wrappers nativos de terceros:** introducen matrices de compatibilidad de ABI/compilador en Windows para captura por proceso y aumentan la fricción de despliegue corporativo.
- **Arquitectura dividida (servicio nativo en Rust/C++ + backend web separado):** duplica artefactos de compilación, protocolos IPC y superficie de mantenimiento para un producto de escritorio local.

## Consecuencias
- Un solo `dotnet build` / `dotnet publish` genera el binario listo para ejecutar en Windows y Linux con únicamente dos paquetes NuGet (`Microsoft.Data.Sqlite` y `Microsoft.ML.OnnxRuntime`).
- El aislamiento de audio por proceso en Windows no depende de paquetes de terceros ni compiladores nativos instalados en la máquina destino.
- Los tests unitarios y E2E se ejecutan de forma homogénea con xUnit y `WebApplicationFactory<Program>` en cualquier sistema operativo.

## Archivos afectados
- `TeamsCopilot.sln`
- `src/TeamsCopilot/TeamsCopilot.csproj`
- `src/TeamsCopilot/Program.cs`
- `src/TeamsCopilot/Services/MeetingEngine.cs`
- `src/TeamsCopilot/Audio/WindowsWasapiProcessLoopback.cs`
- `src/TeamsCopilot/Audio/LinuxPipeWireCapture.cs`
- `scripts/setup.ps1`
- `scripts/start.ps1`
- `scripts/setup.sh`
- `scripts/start.sh`
