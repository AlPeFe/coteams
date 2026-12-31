using System.Globalization;
using Coteams.Contracts;

namespace Coteams.Services;

/// <summary>
/// Spanish prompt builders for the two copilot roles:
/// Transcriber (neutral organizer/notetaker) and Participant (ADR-aware senior architect).
/// </summary>
public static class RolePrompts
{
    public static string FormatTranscript(IReadOnlyList<TranscriptSegment> segments, int maxChars = 24000)
    {
        if (segments.Count == 0)
        {
            return "(Sin transcripción todavía)";
        }

        var lines = new List<string>(segments.Count);
        foreach (var seg in segments)
        {
            var ts = DateTimeOffset
                .FromUnixTimeMilliseconds((long)(seg.Timestamp * 1000.0))
                .ToLocalTime()
                .ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            var marker = seg.IsImportant ? " [★ IMPORTANTE]" : "";
            lines.Add($"[{ts}]{marker} {seg.Speaker}: {seg.Text}");
        }

        var joined = string.Join('\n', lines);
        if (joined.Length <= maxChars)
        {
            return joined;
        }

        return "... (tramo anterior resumido arriba) ...\n" + joined[^maxChars..];
    }

    public static IReadOnlyList<ChatMessage> BuildMessages(
        RoleName role,
        ActionName action,
        string meetingTitle,
        string rollingSummary,
        IReadOnlyList<TranscriptSegment> recentSegments,
        string adrContext = "",
        string userNote = "",
        string userNotes = "")
    {
        var transcriptBlock = FormatTranscript(recentSegments);
        var summaryBlock = string.IsNullOrWhiteSpace(rollingSummary)
            ? "(Todavía no hay resumen rodante)"
            : rollingSummary.Trim();

        string systemPrompt = role == RoleName.Transcriber
            ? "Eres un asistente profesional de reuniones en modo TRANSCRIBER (organizador y notetaker). " +
              "Tu trabajo es escuchar, estructurar lo hablado con fidelidad absoluta, sin inventar acuerdos " +
              "ni atribuir frases a quien no las dijo. Responde siempre en español claro y directo.\n\n" +
              "Formato: conciso, escaneable en segundos, sin relleno ni introducciones innecesarias."
            : "Eres un arquitecto técnico senior en modo PARTICIPANT dentro de una reunión de Teams. " +
              "Además de organizar y resumir la reunión, contrastas activamente lo que se dice con los " +
              "ADRs (Architecture Decision Records) vigentes del proyecto.\n\n" +
              "Reglas estrictas:\n" +
              "1. Cita siempre el ID exacto del ADR (por ejemplo `ADR-0001`) cuando una propuesta " +
              "contradiga, amplíe o requiera revisar una decisión previa.\n" +
              "2. En respuestas en vivo, sé ultra-conciso para que el usuario pueda leerte en 2 segundos " +
              "mientras sigue en la llamada.\n" +
              "3. Distingue hechos verificados en los ADRs de riesgos u opiniones técnicas.\n" +
              "4. Responde en español claro, directo y sin relleno.\n\n" +
              adrContext;

        var contextHeader =
            $"Reunión: {meetingTitle}\n\n" +
            $"## Resumen acumulado hasta ahora\n{summaryBlock}\n\n" +
            $"## Transcripción reciente\n{transcriptBlock}\n";

        if (!string.IsNullOrWhiteSpace(userNotes))
        {
            contextHeader += $"\n## Notas manuales del usuario\n{userNotes.Trim()}\n";
        }

        var instruction = action switch
        {
            ActionName.RollingSummary =>
                "Actualiza el resumen rodante de la reunión en un máximo de 12 líneas usando exactamente " +
                "estas secciones en Markdown:\n" +
                "- **Temas tratados** (2–4 bullets)\n" +
                "- **Decisiones provisionales** (o 'Ninguna cerrada aún')\n" +
                "- **Acciones / pendientes** (con responsable si se nombró)\n" +
                "- **Dudas o bloqueos abiertos**",

            ActionName.Rebut =>
                "El usuario necesita REBATIR o matizar el último argumento de 'Otros' ahora mismo en vivo. " +
                "Entrega EXACTAMENTE:\n" +
                "1. **3 puntos breves para rebatir** (1 línea por punto, citando `ADR-XXXX` si aplica).\n" +
                "2. **1 pregunta directa** para hacer en la reunión que destape el riesgo o la suposición.\n" +
                "Nada más: máxima brevedad para leerlo en 2 segundos.",

            ActionName.Opinion =>
                "Da tu opinión técnica fundamentada sobre lo que se está debatiendo ahora mismo:\n" +
                "- **Postura recomendada** (1 frase clara)\n" +
                "- **Encaje con ADRs** (qué ADRs lo respaldan o entran en conflicto)\n" +
                "- **Riesgos / trade-offs principales** (máx. 3 bullets)\n" +
                "- **Siguiente paso sugerido**",

            ActionName.AdrCheck =>
                "Audita lo dicho en la reunión contra los ADRs cargados:\n" +
                "- **Conflictos o tensiones** (cita `ADR-XXXX` + qué se dijo + por qué choca)\n" +
                "- **Alineaciones confirmadas**\n" +
                "- **Decisiones sin cubrir** que merecen redactar un nuevo ADR (propón título en kebab-case).",

            ActionName.DraftMessage =>
                "Redacta un mensaje breve, profesional y directo listo para copiar y pegar en el chat de " +
                "Microsoft Teams respondiendo a lo último hablado (y citando el ADR relevante si estás " +
                "en modo Participant). Máximo 5 líneas, sin saludos artificiales.",

            ActionName.FinalMinutes =>
                "Genera el ACTA FINAL estructurada en Markdown con estas secciones:\n" +
                "1. **Resumen ejecutivo** (3–5 líneas)\n" +
                "2. **Temas discutidos**\n" +
                "3. **Decisiones tomadas**\n" +
                "4. **Action items** (tabla: Acción | Responsable | Plazo/Estado)\n" +
                "5. **Riesgos y temas abiertos**" +
                (role == RoleName.Participant
                    ? "\n6. **Impacto en ADRs y recomendación de arquitectura** " +
                      "(ADRs existentes afectados, contradicciones detectadas y nuevos ADRs propuestos)."
                    : ""),

            ActionName.ExplainContext =>
                "El usuario ha seleccionado una palabra, frase o fragmento de la transcripción y pide contexto inmediato. " +
                "Responde en Markdown conciso (máximo ~8 líneas), fundamentado en la transcripción, las notas manuales del usuario" +
                (role == RoleName.Participant ? " y los ADRs cargados" : "") + ":\n" +
                "- **Qué significa aquí**: definición o significado exacto dentro de esta reunión.\n" +
                "- **Por qué importa**: impacto práctico, decisión o dependencia en juego.\n" +
                (role == RoleName.Participant
                    ? "- **Contexto ADR / riesgos**: `ADR-XXXX` relacionado o riesgo técnico a tener en cuenta."
                    : "- **Contexto / riesgos**: dependencias o puntos abiertos relevantes en lo hablado."),

            ActionName.Custom =>
                "Responde a la consulta específica del usuario basándote en la reunión" +
                (role == RoleName.Participant ? " y en los ADRs cargados." : "."),

            _ =>
                "Da tu opinión técnica fundamentada sobre lo que se está debatiendo ahora mismo.",
        };

        if (!string.IsNullOrWhiteSpace(userNote))
        {
            instruction += action == ActionName.ExplainContext
                ? $"\n\nFragmento / término señalado por el usuario:\n{userNote.Trim()}"
                : $"\n\nNota / pregunta adicional del usuario:\n{userNote.Trim()}";
        }

        return
        [
            new ChatMessage("system", systemPrompt),
            new ChatMessage("user", $"{contextHeader}\n---\n## Tarea\n{instruction}"),
        ];
    }
}
