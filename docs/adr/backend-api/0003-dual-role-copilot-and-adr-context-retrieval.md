# ADR-0003: Copiloto dual (Transcriber / Participant) con recuperación de ADRs

- **Estado:** Aceptada
- **Fecha:** 2026-12-30
- **Tipología:** backend-api

## Contexto
No todas las reuniones requieren debate técnico ni contraste con decisiones previas. Además, el usuario quiere emplear su propia API key compatible con OpenAI (OpenCode, Mistral 5 Flash u otro proveedor) sin quedar atado a un solo vendor.

## Decisión
Implementar un cliente OpenAI-compatible genérico en C# (`HttpClient` + `IAsyncEnumerable<string>` para streaming SSE) y dos roles conmutables en caliente:
- **`transcriber`:** organiza la reunión, mantiene un resumen rodante y genera el acta final sin inyectar ADRs.
- **`participant`:** amplía `transcriber` cargando archivos `.md` de `ADR_DIR`. Si el corpus total no supera `ADR_FULL_INJECT_MAX_CHARS` (48.000 caracteres), se inyectan todos los ADRs completos; si lo supera, se envía un índice compacto más los top-K recuperados por BM25 local.

## Alternativas consideradas
- **Base vectorial externa (Qdrant/Chroma):** añade infraestructura y dependencias pesadas innecesarias para decenas o pocos cientos de archivos Markdown locales.
- **Un único prompt genérico:** mezcla ruido arquitectónico en reuniones puramente administrativas.

## Consecuencias
- Cero dependencias de bases vectoriales o modelos de embeddings externos.
- Compatible con cualquier proveedor OpenAI (`/v1/chat/completions`), permitiendo usar un modelo rápido en vivo (`LLM_MODEL`) y opcionalmente uno más profundo (`LLM_DEEP_MODEL`) para el acta final.

## Archivos afectados
- `src/TeamsCopilot/Services/AdrStore.cs`
- `src/TeamsCopilot/Services/RolePrompts.cs`
- `src/TeamsCopilot/Services/LlmClient.cs`
- `src/TeamsCopilot/Services/MeetingEngine.cs`
