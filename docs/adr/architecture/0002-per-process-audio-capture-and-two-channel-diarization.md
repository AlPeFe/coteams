# ADR-0002: Captura por proceso y separación en 2 canales (Otros / Yo)

- **Estado:** Aceptada
- **Fecha:** 2026-12-30
- **Tipología:** architecture

## Contexto
Microsoft Teams corporativo suele restringir bots externos en el lobby y no permite registrar apps de Real-time Media sin consentimiento de administrador de Entra ID. Además, Cohere Transcribe 2 Nano no incluye diarización de hablantes, y capturar todo el audio del sistema mezclaría música o notificaciones ajenas a la reunión.

## Decisión
Capturar el audio localmente en **dos canales independientes**:
1. **Canal `Otros`:** filtrado por proceso objetivo (`ms-teams.exe` en Windows mediante WASAPI Process Loopback nativo en C# con `ActivateAudioInterfaceAsync` y `PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE`; en Linux mediante PipeWire/PulseAudio per-process con `pw-record`/`parec`), con respaldo por dispositivo virtual/monitor.
2. **Canal `Yo`:** captura directa del micrófono del usuario (WinMM `waveIn*` en Windows; `pw-record`/`parec` en Linux).

## Alternativas consideradas
- **Bot self-hosted en la reunión (Vexa):** ofrece atribución por participante, pero añade 2–4 GB de RAM de Docker/navegador headless y depende de admisión en lobby corporativo.
- **Diarización acústica en vivo con modelos neuronales pesados:** sobrecarga la CPU del Ryzen 5 PRO durante videollamadas.

## Consecuencias
- Cero fricción con permisos de IT y separación garantizada entre `Yo` y `Otros`.
- No distingue nombres individuales entre los distintos interlocutores remotos (`Otros`), lo cual es suficiente para resumir, redactar y rebatir en vivo.
- Si una actualización de Teams saca el audio por un subproceso fuera del árbol principal, el usuario puede conmutar desde Ajustes al modo dispositivo/monitor.

## Archivos afectados
- `src/TeamsCopilot/Audio/ProcessDiscovery.cs`
- `src/TeamsCopilot/Audio/WindowsWasapiProcessLoopback.cs`
- `src/TeamsCopilot/Audio/LinuxPipeWireCapture.cs`
- `src/TeamsCopilot/Audio/AudioCaptureManager.cs`
