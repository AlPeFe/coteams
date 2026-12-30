# ADR-0001: STT local con Cohere Transcribe 2 Nano vía CrispASR

- **Estado:** Aceptada
- **Fecha:** 2026-12-30
- **Tipología:** architecture

## Contexto
El equipo destino principal es un portátil Windows con AMD Ryzen 5 PRO (CPU x86_64 sin CUDA, compartiendo recursos con Microsoft Teams en videollamada) y también se requiere soporte equivalente en Linux. Necesitamos transcripción multilingüe precisa (español/inglés y jerga técnica) con bajo consumo de RAM/CPU y licencia permisiva.

## Decisión
Usar **Cohere Transcribe 2 Nano** (450M parámetros, Apache 2.0) en formato **GGUF (`q8_0`, ~504 MB)** ejecutado mediante el servidor HTTP local en C++ **CrispASR** (`/v1/audio/transcriptions`), alimentado desde .NET C# por un segmentador VAD que agrupa bloques de **4 a 12 segundos** en pausas naturales (con Silero VAD ONNX vía `Microsoft.ML.OnnxRuntime` y respaldo energético RMS).

## Alternativas consideradas
- **Telegram TinyASR (~34 MB, INT4):** consumo mínimo y streaming nativo, pero mayor tasa de error en reuniones reales con habla espontánea (27,7% vs 14,7% en AMI) y organizado en packs separados por idioma.
- **Inferencia local con frameworks pesados de deep learning:** exige 1,5–3 GB de RAM adicionales y mayor latencia en CPU sin CUDA.
- **API STT en la nube:** obliga a enviar audio crudo de reuniones corporativas fuera del equipo.

## Consecuencias
- El audio de las reuniones nunca sale del equipo; solo sale texto cuando el usuario consulta al LLM.
- Al no ser streaming token a token, la transcripción aparece por bloques cada ~4–12 s (latencia asumible para resumir y rebatir en vivo).
- Cambiar de modelo STT en el futuro (p. ej. Parakeet TDT o Rumble-2-Flash) solo exige sustituir el archivo `.gguf` en `models/`.

## Archivos afectados
- `src/TeamsCopilot/Services/SttClient.cs`
- `src/TeamsCopilot/Audio/VadChunker.cs`
- `scripts/setup.ps1`
- `scripts/setup.sh`
