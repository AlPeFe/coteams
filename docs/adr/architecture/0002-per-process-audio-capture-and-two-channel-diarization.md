# ADR-0002: Captura por proceso y separación en 2 canales (Otros / Yo)

- **Estado:** Aceptada
- **Fecha:** 2026-12-30
- **Tipología:** architecture

## Contexto
Microsoft Teams corporativo suele restringir bots externos en el lobby y no permite registrar apps de Real-time Media sin consentimiento de administrador de Entra ID. Además, Cohere Transcribe 2 Nano no incluye diarización de hablantes, y capturar todo el audio del sistema mezclaría música o notificaciones ajenas a la reunión.

## Decisión
Capturar el audio localmente en **dos canales independientes**, soportando tanto **Microsoft Teams Desktop** como **Microsoft Teams PWA en navegador** (imprescindible en Linux donde no existe cliente nativo oficial, y habitual también en Windows):
1. **Canal `Otros`:** detección automática (`TEAMS_PROCESS_NAME=auto`) de Teams Desktop (`ms-teams.exe`) y ventanas/streams de Teams PWA (URLs `teams.microsoft.com` / `teams.cloud.microsoft` / `teams.live.com`, App ID oficial `cifhbcnohmdccbgoicgdjpfamggdegmo` o título de ventana `Microsoft Teams`). En Windows captura el árbol de proceso mediante WASAPI Process Loopback nativo en C# (`ActivateAudioInterfaceAsync` + `PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE`); en Linux aísla el `sink-input` específico de Teams PWA en PipeWire/PulseAudio (`pw-record`/`parec`) sin mezclar otras pestañas del navegador, con respaldo por dispositivo virtual/monitor.
2. **Canal `Yo`:** captura directa del micrófono del usuario (WinMM `waveIn*` en Windows; `pw-record`/`parec` en Linux).

## Alternativas consideradas
- **Bot self-hosted en la reunión (Vexa):** ofrece atribución por participante, pero añade 2–4 GB de RAM de Docker/navegador headless y depende de admisión en lobby corporativo.
- **Diarización acústica en vivo con modelos neuronales pesados:** sobrecarga la CPU del Ryzen 5 PRO durante videollamadas.

## Consecuencias
- Cero fricción con permisos de IT y separación garantizada entre `Yo` y `Otros`.
- No distingue nombres individuales entre los distintos interlocutores remotos (`Otros`), lo cual es suficiente para resumir, redactar y rebatir en vivo.
- Si una actualización de Teams saca el audio por un subproceso fuera del árbol principal, el usuario puede conmutar desde Ajustes al modo dispositivo/monitor.

## Archivos afectados
- `src/Coteams/Audio/ProcessDiscovery.cs`
- `src/Coteams/Audio/WindowsWasapiProcessLoopback.cs`
- `src/Coteams/Audio/LinuxPipeWireCapture.cs`
- `src/Coteams/Audio/AudioCaptureManager.cs`
