(() => {
  const state = {
    role: "participant",
    language: "auto",
    listening: false,
    viewingMeetingId: null,
    recordingMeetingId: null,
    recordingMeetingTitle: "",
    activeView: "live",
    meetings: [],
    adrs: [],
    segments: [],
    insights: [],
    seenSegmentIds: new Set(),
    seenInsightIds: new Set(),
    unreadByMeeting: {},
    backgroundJobs: new Set(),
    streamingMeetings: new Set(),
    startedAt: null,
    timerHandle: null,
    ws: null,
  };

  const $ = (id) => document.getElementById(id);

  const els = {
    frame: $("workspace-frame"),
    btnOpenSidebar: $("btn-open-sidebar"),
    btnCloseSidebar: $("btn-close-sidebar"),
    btnToggleTranscript: $("btn-toggle-transcript"),
    btnCloseInspector: $("btn-close-inspector"),
    btnNewMeeting: $("btn-new-meeting"),
    meetingsList: $("meetings-list"),
    sidebarAdrsGroup: $("sidebar-adrs-group"),
    sidebarAdrList: $("sidebar-adr-list"),
    adrBadge: $("adr-badge"),
    llmBadge: $("llm-badge"),
    llmDot: $("llm-dot"),
    llmBadgeText: $("llm-badge-text"),
    btnSettings: $("btn-settings"),
    btnTheme: $("btn-theme"),
    themeIcon: $("theme-icon"),

    btnNextSession: $("btn-next-session"),
    btnPopoutMeeting: $("btn-popout-meeting"),
    btnExport: $("btn-export"),
    btnToggleSession: $("btn-toggle-session"),
    btnToggleLabel: $("btn-toggle-label"),
    liveElsewhereBar: $("live-elsewhere-bar"),
    liveElsewhereText: $("live-elsewhere-text"),
    btnJumpLive: $("btn-jump-live"),
    alertBanner: $("alert-banner"),

    meetingTitleInput: $("meeting-title-input"),
    capturePill: $("capture-pill"),
    captureText: $("capture-text"),
    meetingTimer: $("meeting-timer"),
    roleTranscriber: $("role-transcriber"),
    roleParticipant: $("role-participant"),
    langSelect: $("lang-select"),

    viewLive: $("view-live"),
    viewNotes: $("view-notes"),
    canvasEmpty: $("canvas-empty"),
    copilotHeading: $("copilot-heading"),
    liveSummarySection: $("live-summary-section"),
    copilotSection: $("copilot-section"),
    btnCopySummary: $("btn-copy-summary"),
    btnCopyMinutes: $("btn-copy-minutes"),
    btnGenerateMinutes: $("btn-generate-minutes"),
    activeResponseSlot: $("active-response-slot"),
    insightsFeed: $("insights-feed"),
    rollingSummaryBody: $("rolling-summary-body"),
    finalMinutesBody: $("final-minutes-body"),

    customAskForm: $("custom-ask-form"),
    customAskInput: $("custom-ask-input"),
    pillSendBtn: document.querySelector(".pill-send"),

    segmentCount: $("segment-count"),
    transcriptSearch: $("transcript-search"),
    transcriptList: $("transcript-list"),
    manualForm: $("manual-form"),
    manualSpeaker: $("manual-speaker"),
    manualText: $("manual-text"),

    adrDialog: $("adr-dialog"),
    adrModalBadge: $("adr-modal-badge"),
    adrModalTitle: $("adr-modal-title"),
    adrModalMeta: $("adr-modal-meta"),
    adrModalContent: $("adr-modal-content"),
    btnCloseAdr: $("btn-close-adr"),

    settingsDialog: $("settings-dialog"),
    settingsPanelTitle: $("settings-panel-title"),
    settingsPanelDesc: $("settings-panel-desc"),
    btnCloseSettings: $("btn-close-settings"),
    cfgRemoteMode: $("cfg-remote-mode"),
    cfgProcessSelect: $("cfg-process-select"),
    btnRefreshAudio: $("btn-refresh-audio"),
    cfgRemoteDevice: $("cfg-remote-device"),
    cfgMicDevice: $("cfg-mic-device"),
    cfgEnableMic: $("cfg-enable-mic"),
    cfgAdrDir: $("cfg-adr-dir"),
    btnReloadAdrs: $("btn-reload-adrs"),
    adrListPreview: $("adr-list-preview"),
    cfgLlmUrl: $("cfg-llm-url"),
    cfgLlmModel: $("cfg-llm-model"),
    cfgLlmDeepModel: $("cfg-llm-deep-model"),
    cfgLlmKey: $("cfg-llm-key"),
    btnSaveLlm: $("btn-save-llm"),
    sttHealthText: $("stt-health-text"),
    setupPrompts: $("setup-prompts"),
    setupSttRow: $("setup-stt-row"),
    setupSttDesc: $("setup-stt-desc"),
    btnPromptDownloadStt: $("btn-prompt-download-stt"),
    btnPromptExternalStt: $("btn-prompt-external-stt"),
    inlineDownloadWrap: $("inline-download-wrap"),
    inlineDownloadMsg: $("inline-download-msg"),
    inlineDownloadPct: $("inline-download-pct"),
    inlineDownloadFill: $("inline-download-fill"),
    setupLlmRow: $("setup-llm-row"),
    btnPromptConfigLlm: $("btn-prompt-config-llm"),

    prefSttSection: $("pref-stt-section"),
    prefLlmSection: $("pref-llm-section"),
    cfgSttPreset: $("cfg-stt-preset"),
    sttQuantField: $("stt-quant-field"),
    cfgSttQuant: $("cfg-stt-quant"),
    sttLocalPanel: $("stt-local-panel"),
    sttLocalStatus: $("stt-local-status"),
    btnInstallLocalStt: $("btn-install-local-stt"),
    sttDownloadWrap: $("stt-download-wrap"),
    sttDownloadMsg: $("stt-download-msg"),
    sttDownloadPct: $("stt-download-pct"),
    sttDownloadFill: $("stt-download-fill"),
    sttExternalPanel: $("stt-external-panel"),
    cfgSttUrl: $("cfg-stt-url"),
    cfgSttModel: $("cfg-stt-model"),
    cfgSttKey: $("cfg-stt-key"),
    btnSaveStt: $("btn-save-stt"),

    cfgLlmPreset: $("cfg-llm-preset"),
    llmSaveStatus: $("llm-save-status"),
  };

  const STT_PRESETS = {
    local: { mode: "local", url: "http://127.0.0.1:8081", model: "cohere-transcribe-2-nano-q5_k.gguf" },
    openai: { mode: "external", url: "https://api.openai.com/v1", model: "gpt-4o-mini-transcribe" },
    mistral: { mode: "external", url: "https://api.mistral.ai/v1", model: "voxtral-mini-latest" },
    groq: { mode: "external", url: "https://api.groq.com/openai/v1", model: "whisper-large-v3-turbo" },
    custom: { mode: "external", url: "", model: "" },
  };

  let localCatalog = [
    { id: "cohere-q5_k", label: "Cohere Nano Q5_K · Recomendado (~339 MB)", file_name: "cohere-transcribe-2-nano-q5_k.gguf", size_mb: 339, description: "Mejor precisión en Dev, reuniones, llamadas y español.", installed: false },
    { id: "cohere-q8_0", label: "Cohere Nano Q8_0 · Máxima precisión (~504 MB)", file_name: "cohere-transcribe-2-nano-q8_0.gguf", size_mb: 504, description: "Máxima fidelidad para Cohere Nano.", installed: false },
    { id: "cohere-q4_k", label: "Cohere Nano Q4_K · Mínimo (~283 MB)", file_name: "cohere-transcribe-2-nano-q4_k.gguf", size_mb: 283, description: "Peso mínimo en disco y RAM.", installed: false },
    { id: "parakeet-v3-q8_0", label: "Parakeet v3 Q8_0 · 4× más rápido · 25 idiomas UE (~674 MB)", file_name: "parakeet-tdt-0.6b-v3-q8_0.gguf", size_mb: 674, description: "Ultra-rápido en CPU y 25 idiomas europeos.", installed: false },
    { id: "parakeet-v3-q5_0", label: "Parakeet v3 Q5_0 · Rápido y ligero · 25 idiomas UE (~470 MB)", file_name: "parakeet-tdt-0.6b-v3-q5_0.gguf", size_mb: 470, description: "Parakeet v3 compacto para 25 idiomas europeos.", installed: false },
  ];

  const LLM_PRESETS = {
    mistral: { url: "https://api.mistral.ai/v1", model: "mistral-small-latest" },
    opencode: { url: "https://opencode.ai/zen/v1", model: "grok-code" },
    openai: { url: "https://api.openai.com/v1", model: "gpt-4.1-mini" },
    deepseek: { url: "https://api.deepseek.com/v1", model: "deepseek-chat" },
    ollama: { url: "http://127.0.0.1:11434/v1", model: "qwen2.5:7b" },
    custom: { url: "", model: "" },
  };

  const ACTION_LABELS = {
    rebut: "Rebatir con ADRs",
    opinion: "Opinión técnica",
    adr_check: "Auditoría ADR",
    draft_message: "Borrador para Teams",
    rolling_summary: "Resumen rodante",
    final_minutes: "Acta final",
    custom: "Consulta",
  };

  function getMeetingTitle() {
    return (els.meetingTitleInput.textContent || "").trim();
  }

  function setMeetingTitle(text) {
    els.meetingTitleInput.textContent = text || "Nueva reunión de Teams";
  }

  function showAlert(msg) {
    if (!msg) {
      els.alertBanner.classList.add("hidden");
      els.alertBanner.textContent = "";
      return;
    }
    els.alertBanner.textContent = msg;
    els.alertBanner.classList.remove("hidden");
  }

  function formatTime(epochSec) {
    const d = new Date(epochSec * 1000);
    return d.toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" });
  }

  function formatElapsed(sec) {
    const m = Math.floor(sec / 60).toString().padStart(2, "0");
    const s = Math.floor(sec % 60).toString().padStart(2, "0");
    return `${m}:${s}`;
  }

  function escapeHtml(text) {
    return String(text || "")
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;");
  }

  function renderInlineMarkdown(text) {
    let safe = escapeHtml(text || "");
    safe = safe
      .replace(/\*\*([^*]+)\*\*/g, "<strong>$1</strong>")
      .replace(/(^|[^*])\*([^*\n]+)\*/g, "$1<em>$2</em>")
      .replace(/`([^`]+)`/g, "<code>$1</code>");
    safe = safe.replace(
      /\b(ADR-\d{1,5})\b/g,
      '<button type="button" class="adr-cite" data-adr-id="$1">$1</button>'
    );
    return safe;
  }

  function renderRichText(md) {
    const lines = String(md || "").replace(/\r\n/g, "\n").split("\n");
    const out = [];
    let listTag = null;
    let paraLines = [];

    const flushPara = () => {
      if (!paraLines.length) return;
      out.push(`<p>${renderInlineMarkdown(paraLines.join(" "))}</p>`);
      paraLines = [];
    };

    const closeList = () => {
      if (!listTag) return;
      out.push(`</${listTag}>`);
      listTag = null;
    };

    for (const rawLine of lines) {
      const line = rawLine.trim();
      if (!line) {
        flushPara();
        closeList();
        continue;
      }

      if (/^---+$/.test(line) || /^\*\*\*+$/.test(line)) {
        flushPara();
        closeList();
        out.push("<hr />");
        continue;
      }

      const hMatch = line.match(/^(#{1,4})\s+(.+)$/);
      if (hMatch) {
        flushPara();
        closeList();
        const level = Math.min(4, Math.max(2, hMatch[1].length));
        out.push(`<h${level}>${renderInlineMarkdown(hMatch[2])}</h${level}>`);
        continue;
      }

      const quoteMatch = line.match(/^>\s?(.*)$/);
      if (quoteMatch) {
        flushPara();
        closeList();
        out.push(`<blockquote>${renderInlineMarkdown(quoteMatch[1])}</blockquote>`);
        continue;
      }

      const ulMatch = line.match(/^[-*•]\s+(.+)$/);
      if (ulMatch) {
        flushPara();
        if (listTag !== "ul") {
          closeList();
          listTag = "ul";
          out.push("<ul>");
        }
        out.push(`<li>${renderInlineMarkdown(ulMatch[1])}</li>`);
        continue;
      }

      const olMatch = line.match(/^\d+[.)]\s+(.+)$/);
      if (olMatch) {
        flushPara();
        if (listTag !== "ol") {
          closeList();
          listTag = "ol";
          out.push("<ol>");
        }
        out.push(`<li>${renderInlineMarkdown(olMatch[1])}</li>`);
        continue;
      }

      closeList();
      paraLines.push(line);
    }

    flushPara();
    closeList();
    return out.join("");
  }

  let currentSummaryMarkdown = "";
  let currentMinutesMarkdown = "";

  function syncActionButtonsState() {
    const busy = Boolean(state.viewingMeetingId && state.streamingMeetings.has(state.viewingMeetingId));
    document.querySelectorAll("[data-action]").forEach((btn) => {
      btn.disabled = busy;
    });
    if (els.pillSendBtn) {
      els.pillSendBtn.disabled = busy;
    }
    if (els.btnGenerateMinutes) {
      els.btnGenerateMinutes.textContent = busy
        ? "Generando..."
        : currentMinutesMarkdown
          ? "Regenerar acta"
          : "Generar acta";
    }
  }

  function syncTimer() {
    if (state.timerHandle) {
      clearInterval(state.timerHandle);
      state.timerHandle = null;
    }
    const isViewingLive = state.listening && state.recordingMeetingId && state.recordingMeetingId === state.viewingMeetingId;
    if (!state.listening || !state.startedAt) {
      els.meetingTimer.classList.add("hidden");
      return;
    }
    const tick = () => {
      const elapsed = Math.max(0, Date.now() / 1000 - state.startedAt);
      const formatted = formatElapsed(elapsed);
      els.meetingTimer.textContent = formatted;
      if (state.recordingMeetingId && state.recordingMeetingId !== state.viewingMeetingId) {
        els.liveElsewhereText.textContent = `Escuchando en «${state.recordingMeetingTitle || "otra sesión"}» · ${formatted}`;
      }
    };
    tick();
    els.meetingTimer.classList.toggle("hidden", !isViewingLive);
    state.timerHandle = setInterval(tick, 1000);
  }

  function syncSessionControls() {
    const isViewingLive = Boolean(
      state.listening && state.recordingMeetingId && state.recordingMeetingId === state.viewingMeetingId
    );
    const isLiveElsewhere = Boolean(
      state.listening && state.recordingMeetingId && state.recordingMeetingId !== state.viewingMeetingId
    );

    els.btnNextSession.classList.toggle("hidden", !state.listening);
    els.btnPopoutMeeting.disabled = !state.viewingMeetingId;
    els.btnExport.disabled = !state.viewingMeetingId;

    els.liveElsewhereBar.classList.toggle("hidden", !isLiveElsewhere);
    if (isLiveElsewhere) {
      const liveMeeting = state.meetings.find((m) => m.id === state.recordingMeetingId);
      if (liveMeeting?.title) state.recordingMeetingTitle = liveMeeting.title;
      els.liveElsewhereText.textContent = `Escuchando en «${state.recordingMeetingTitle || "otra sesión"}»`;
    }

    if (isViewingLive) {
      els.btnToggleSession.classList.add("is-live");
      els.btnToggleLabel.textContent = "Detener";
      els.btnToggleSession.title = "Detener escucha de Teams";
    } else if (isLiveElsewhere) {
      els.btnToggleSession.classList.remove("is-live");
      els.btnToggleLabel.textContent = "Escuchar aquí";
      els.btnToggleSession.title = "Cerrar la sesión anterior (con acta en segundo plano) y escuchar aquí";
    } else {
      els.btnToggleSession.classList.remove("is-live");
      els.btnToggleLabel.textContent = "Escuchar";
      els.btnToggleSession.title = "Iniciar escucha de Teams";
    }

    syncTimer();
  }

  function updateCaptureUI(capture) {
    const status = capture?.status || "idle";
    const isLive =
      status.startsWith("process-loopback") ||
      status.startsWith("pipewire") ||
      status.startsWith("pulse") ||
      status.startsWith("device:") ||
      status.startsWith("fallback-device") ||
      status === "mock-ready";

    state.listening = isLive;
    const isViewingLive = isLive && state.recordingMeetingId && state.recordingMeetingId === state.viewingMeetingId;

    els.capturePill.className =
      "meta-status " +
      (isViewingLive ? "status-live" : status.includes("unavailable") ? "status-warn" : "status-idle");

    if (isViewingLive) {
      els.captureText.textContent =
        status === "mock-ready"
          ? "Simulador activo"
          : status.startsWith("fallback-device:")
            ? "Escuchando monitor de audio"
            : "Escuchando Teams";
      if (!state.startedAt) state.startedAt = Date.now() / 1000;
    } else if (isLive) {
      els.captureText.textContent = "Consultando sesión";
      if (!state.startedAt) state.startedAt = Date.now() / 1000;
    } else {
      els.captureText.textContent = status.includes("unavailable") ? "Sin audio de Teams" : "En espera";
      state.startedAt = null;
      state.recordingMeetingId = null;
    }

    syncSessionControls();
    renderMeetings();

    if (capture?.warnings?.length) {
      showAlert(capture.warnings.join(" · "));
    } else {
      showAlert("");
    }
  }

  function setView(viewName) {
    state.activeView = viewName;
    document.querySelectorAll(".ghost-tab").forEach((t) => {
      const active = t.dataset.view === viewName;
      t.classList.toggle("active", active);
      t.setAttribute("aria-selected", String(active));
    });
    els.viewLive.classList.toggle("active", viewName === "live");
    els.viewNotes.classList.toggle("active", viewName === "notes");
  }

  function setInspectorOpen(open) {
    els.frame.classList.toggle("inspector-open", open);
    els.btnToggleTranscript.setAttribute("aria-pressed", String(open));
  }

  function updateRoleUI() {
    const isParticipant = state.role === "participant";
    els.roleTranscriber.classList.toggle("active", !isParticipant);
    els.roleTranscriber.setAttribute("aria-pressed", String(!isParticipant));
    els.roleParticipant.classList.toggle("active", isParticipant);
    els.roleParticipant.setAttribute("aria-pressed", String(isParticipant));
    els.sidebarAdrsGroup.classList.toggle("hidden", !isParticipant);
    els.copilotHeading.textContent = isParticipant
      ? "Listo para escuchar Microsoft Teams (Desktop o PWA) con contexto de ADRs."
      : "Modo Transcriber · organizador neutro de reuniones (Desktop o PWA).";
    document.querySelectorAll(".participant-only").forEach((el) => {
      el.classList.toggle("hidden", !isParticipant);
    });
  }

  function renderMeetings() {
    if (!state.meetings.length) {
      els.meetingsList.innerHTML = '<li class="nav-empty">Sin reuniones</li>';
      return;
    }
    els.meetingsList.innerHTML = state.meetings
      .map((m) => {
        const active = m.id === state.viewingMeetingId ? "active" : "";
        const isLive = m.id === state.recordingMeetingId && state.listening;
        const isBgJob = state.backgroundJobs.has(m.id);
        const unread = state.unreadByMeeting[m.id] || 0;
        const dot = isLive ? '<span class="nav-live-dot" title="Escuchando en vivo"></span>' : "";
        let tag = "";
        if (isBgJob) {
          tag = '<span class="nav-meta-tag is-muted">Acta...</span>';
        } else if (unread > 0 && m.id !== state.viewingMeetingId) {
          tag = `<span class="nav-meta-tag">+${unread}</span>`;
        }
        const delBtn = isLive
          ? ""
          : `<button type="button" class="nav-del-btn" data-delete-meeting-id="${escapeHtml(m.id)}" title="Eliminar reunión" aria-label="Eliminar reunión"><svg class="icon" viewBox="0 0 24 24" aria-hidden="true"><path d="M18 6 6 18M6 6l12 12" /></svg></button>`;
        return `<li class="nav-item-wrap"><button type="button" class="nav-row ${active}" data-meeting-id="${escapeHtml(m.id)}">${dot}<span class="truncate">${escapeHtml(m.title)}</span>${tag}</button>${delBtn}</li>`;
      })
      .join("");
  }

  function renderAdrs(items) {
    state.adrs = items || [];
    els.adrBadge.textContent = String(state.adrs.length);

    if (!state.adrs.length) {
      els.sidebarAdrList.innerHTML = '<li class="nav-empty">Sin archivos</li>';
      els.adrListPreview.innerHTML = "";
      return;
    }

    els.sidebarAdrList.innerHTML = state.adrs
      .map(
        (d) =>
          `<li><button type="button" class="nav-row" data-adr-id="${escapeHtml(d.adr_id)}"><span class="nav-adr-num">${escapeHtml(d.adr_id.replace(/^ADR-/i, ""))}</span><span class="truncate">${escapeHtml(d.title.replace(/^ADR-\d+:\s*/i, ""))}</span></button></li>`
      )
      .join("");

    els.adrListPreview.innerHTML = state.adrs
      .map(
        (d) =>
          `<div class="adr-row"><strong>${escapeHtml(d.adr_id)}</strong> · ${escapeHtml(d.title.replace(/^ADR-\d+:\s*/i, ""))} <span class="modal-sub">(${escapeHtml(d.status)})</span></div>`
      )
      .join("");
  }

  function segmentKey(seg, idx) {
    return seg.id != null ? String(seg.id) : `${seg.timestamp}-${seg.speaker}-${idx}`;
  }

  function insightKey(ins, idx) {
    return ins.id != null ? String(ins.id) : `${ins.created_at}-${ins.kind}-${idx}`;
  }

  function markHistorySeen() {
    state.seenSegmentIds = new Set(state.segments.map((s, i) => segmentKey(s, i)));
    state.seenInsightIds = new Set(state.insights.map((ins, i) => insightKey(ins, i)));
  }

  function renderTranscript(animateNew = false) {
    const query = els.transcriptSearch.value.trim().toLowerCase();
    const filtered = query
      ? state.segments.filter(
          (s) =>
            s.text.toLowerCase().includes(query) ||
            s.speaker.toLowerCase().includes(query)
        )
      : state.segments;

    els.segmentCount.textContent = String(state.segments.length);

    if (!filtered.length) {
      els.transcriptList.innerHTML = query
        ? '<p class="inspector-empty">Sin coincidencias.</p>'
        : '<p class="inspector-empty">El audio de Teams aparecerá aquí separando Otros y Yo.</p>';
      return;
    }

    // Group consecutive segments from the same speaker within 60s into clean readable turns.
    const groups = [];
    filtered.forEach((seg, idx) => {
      const key = segmentKey(seg, idx);
      const isNew = animateNew && !state.seenSegmentIds.has(key);
      state.seenSegmentIds.add(key);
      const isMe = seg.speaker.toLowerCase() === "yo" || seg.channel === "local";
      const prev = groups[groups.length - 1];
      if (prev && prev.isMe === isMe && prev.speaker === seg.speaker && Math.abs(seg.timestamp - prev.lastTs) <= 60) {
        prev.texts.push(seg.text);
        prev.lastTs = seg.timestamp;
        if (isNew) prev.isNew = true;
      } else {
        groups.push({
          speaker: seg.speaker,
          isMe,
          timestamp: seg.timestamp,
          lastTs: seg.timestamp,
          texts: [seg.text],
          isNew,
        });
      }
    });

    els.transcriptList.innerHTML = groups
      .map(
        (g) => `
          <div class="bubble-wrap ${g.isMe ? "is-me" : ""} ${g.isNew ? "is-entering" : ""}">
            <div class="bubble-meta">
              <span>${escapeHtml(g.speaker)}</span>
              <span>${formatTime(g.timestamp)}</span>
            </div>
            <div class="bubble">${escapeHtml(g.texts.join(" "))}</div>
          </div>`
      )
      .join("");
    els.transcriptList.scrollTop = els.transcriptList.scrollHeight;
  }

  function buildEntryHtml(kind, content, timestamp, isStreaming = false, isEntering = false) {
    const label = ACTION_LABELS[kind] || kind;
    const timeStr = isStreaming ? "generando..." : formatTime(timestamp);
    return `
      <article class="entry ${isEntering ? "is-entering" : ""}">
        <div class="entry-head">
          <span class="entry-label"><strong>${escapeHtml(label)}</strong> · ${escapeHtml(timeStr)}</span>
          <button type="button" class="entry-copy-btn" data-copy-text="${escapeHtml(content)}" ${isStreaming ? "disabled" : ""}>Copiar</button>
        </div>
        <div class="entry-body md-prose">${content ? renderRichText(content) : '<p class="muted-copy">Analizando...</p>'}</div>
      </article>`;
  }

  function syncLiveEmptyState() {
    const copilotItems = state.insights.filter(
      (ins) => ins.kind !== "rolling_summary" && ins.kind !== "final_minutes"
    );
    const hasSummary = Boolean(currentSummaryMarkdown);
    const hasCopilot = copilotItems.length > 0 || Boolean(els.activeResponseSlot.innerHTML.trim());
    els.liveSummarySection.classList.toggle("hidden", !hasSummary);
    els.copilotSection.classList.toggle("hidden", !hasCopilot);
    els.canvasEmpty.classList.toggle("hidden", hasSummary || hasCopilot);
  }

  function renderInsights(animateNew = false) {
    // Keep rolling_summary & final_minutes in their dedicated documents, NEVER mixed into Copilot Q&A!
    const copilotItems = state.insights.filter(
      (ins) => ins.kind !== "rolling_summary" && ins.kind !== "final_minutes"
    );
    els.insightsFeed.innerHTML = copilotItems
      .map((ins, idx) => {
        const key = insightKey(ins, idx);
        const isNew = animateNew && !state.seenInsightIds.has(key);
        state.seenInsightIds.add(key);
        return buildEntryHtml(ins.kind, ins.content, ins.created_at, false, isNew);
      })
      .join("");
    syncLiveEmptyState();
    syncActionButtonsState();
  }

  function updateNotesPanels(meeting) {
    currentSummaryMarkdown = meeting?.rolling_summary || "";
    currentMinutesMarkdown = meeting?.final_minutes || "";

    if (currentSummaryMarkdown) {
      els.rollingSummaryBody.classList.remove("muted-copy");
      els.rollingSummaryBody.innerHTML = renderRichText(currentSummaryMarkdown);
    } else {
      els.rollingSummaryBody.classList.add("muted-copy");
      els.rollingSummaryBody.textContent = "Todavía no se ha generado un resumen.";
    }

    if (currentMinutesMarkdown) {
      els.finalMinutesBody.classList.remove("muted-copy");
      els.finalMinutesBody.innerHTML = renderRichText(currentMinutesMarkdown);
      els.btnCopyMinutes.classList.remove("hidden");
    } else {
      els.finalMinutesBody.classList.add("muted-copy");
      els.finalMinutesBody.textContent =
        "Pulsa «Generar acta» (F5) al terminar para obtener un documento ordenado con decisiones, responsables e impacto en ADRs.";
      els.btnCopyMinutes.classList.add("hidden");
    }

    syncLiveEmptyState();
    syncActionButtonsState();
  }

  async function openAdrViewer(adrId) {
    const res = await fetch(`/api/adrs/${encodeURIComponent(adrId)}`);
    if (!res.ok) return;
    const doc = await res.json();
    els.adrModalBadge.textContent = doc.adr_id;
    els.adrModalTitle.textContent = doc.title.replace(/^ADR-\d+:\s*/i, "");
    els.adrModalMeta.textContent = `${doc.category} · ${doc.status} · ${doc.rel_path}`;
    els.adrModalContent.innerHTML = renderRichText(doc.content);
    els.adrDialog.showModal();
  }

  function syncMeetingQueryParam(meetingId) {
    try {
      const url = new URL(location.href);
      if (meetingId) url.searchParams.set("meeting", meetingId);
      else url.searchParams.delete("meeting");
      history.replaceState(null, "", url.toString());
    } catch {
      // Ignore history API restrictions.
    }
  }

  async function refreshMeetingsList() {
    const res = await fetch("/api/meetings");
    const data = await res.json();
    state.meetings = data.meetings || [];
    if (data.recording_meeting_id !== undefined) {
      state.recordingMeetingId = data.recording_meeting_id || null;
      const liveM = state.meetings.find((m) => m.id === state.recordingMeetingId);
      if (liveM) state.recordingMeetingTitle = liveM.title;
    }
    if (Array.isArray(data.background_jobs)) {
      state.backgroundJobs = new Set(data.background_jobs);
    }
    renderMeetings();
    syncSessionControls();
  }

  async function loadMeeting(meetingId, updateUrl = true) {
    const res = await fetch(`/api/meetings/${encodeURIComponent(meetingId)}`);
    if (!res.ok) return;
    const data = await res.json();
    state.viewingMeetingId = data.meeting.id;
    state.unreadByMeeting[data.meeting.id] = 0;
    if (data.recording_meeting_id !== undefined) {
      state.recordingMeetingId = data.recording_meeting_id || null;
    }
    if (Array.isArray(data.background_jobs)) {
      state.backgroundJobs = new Set(data.background_jobs);
    }
    setMeetingTitle(data.meeting.title);
    state.segments = data.segments || [];
    state.insights = data.insights || [];
    markHistorySeen();
    els.activeResponseSlot.innerHTML = "";
    if (updateUrl) syncMeetingQueryParam(data.meeting.id);
    renderMeetings();
    renderTranscript(false);
    renderInsights(false);
    updateNotesPanels(data.meeting);
    syncSessionControls();
    els.frame.classList.remove("sidebar-open");
  }

  async function refreshStatus() {
    const res = await fetch("/api/status");
    const data = await res.json();

    state.role = data.role;
    state.language = data.language;
    els.langSelect.value = data.language;
    state.recordingMeetingId = data.recording_meeting_id || null;
    state.recordingMeetingTitle = data.recording_meeting?.title || "";
    state.backgroundJobs = new Set(data.background_jobs || []);

    const requestedMeetingId = new URLSearchParams(location.search).get("meeting");
    if (!state.viewingMeetingId) {
      state.viewingMeetingId = requestedMeetingId || data.active_meeting?.id || null;
    }

    updateRoleUI();
    updateCaptureUI(data.capture);

    els.cfgAdrDir.value = data.adrs.dir || "./docs/adr";
    renderAdrs(data.adrs.items || []);

    els.cfgLlmUrl.value = data.llm.base_url || "";
    els.cfgLlmModel.value = data.llm.model || "";
    els.cfgLlmDeepModel.value = data.llm.deep_model || "";
    els.cfgLlmPreset.value = detectLlmPreset(data.llm.base_url);
    els.llmDot.classList.toggle("ok", Boolean(data.llm.configured));
    els.llmBadgeText.textContent = data.llm.configured ? data.llm.model : "Conectar modelo";
    els.llmSaveStatus.textContent = data.llm.configured
      ? `Activo · ${data.llm.model}`
      : "Sin API Key configurada";

    applySttConfigUI(data.stt_config, data.stt);
    updateSetupPrompts(data.stt_config, data.stt, data.llm);

    if (data.defaults) {
      els.cfgRemoteMode.value = data.defaults.audio_remote_mode || "process";
    }

    await refreshMeetingsList();

    if (state.viewingMeetingId && state.viewingMeetingId !== data.active_meeting?.id) {
      await loadMeeting(state.viewingMeetingId, false);
    } else {
      if (data.active_meeting?.title) {
        setMeetingTitle(data.active_meeting.title);
      }
      state.segments = data.segments || [];
      state.insights = data.insights || [];
      markHistorySeen();
      renderTranscript(false);
      renderInsights(false);
      updateNotesPanels(data.active_meeting);
      syncSessionControls();
    }
  }

  function detectLlmPreset(baseUrl) {
    const u = (baseUrl || "").toLowerCase();
    if (u.includes("api.mistral.ai")) return "mistral";
    if (u.includes("opencode.ai")) return "opencode";
    if (u.includes("api.openai.com")) return "openai";
    if (u.includes("api.deepseek.com")) return "deepseek";
    if (u.includes("11434")) return "ollama";
    return "custom";
  }

  function detectSttPreset(sttConfig) {
    if (!sttConfig || sttConfig.mode === "local") return "local";
    const u = (sttConfig.base_url || "").toLowerCase();
    if (u.includes("api.openai.com")) return "openai";
    if (u.includes("api.mistral.ai")) return "mistral";
    if (u.includes("api.groq.com")) return "groq";
    return "custom";
  }

  function syncSttPanelVisibility() {
    const isLocal = els.cfgSttPreset.value === "local";
    els.sttLocalPanel.classList.toggle("hidden", !isLocal);
    els.sttQuantField.classList.toggle("hidden", !isLocal);
    els.sttExternalPanel.classList.toggle("hidden", isLocal);
  }

  function getSelectedLocalModel() {
    const id = els.cfgSttQuant.value || "cohere-q5_k";
    return localCatalog.find((m) => m.id === id) || localCatalog[0];
  }

  function refreshLocalModelHint() {
    const selected = getSelectedLocalModel();
    if (!selected) return;
    if (selected.installed) {
      els.sttLocalStatus.textContent = `Instalado · ${selected.description || selected.file_name}`;
      els.btnInstallLocalStt.textContent = "Activar / verificar";
    } else {
      els.sttLocalStatus.textContent = `No descargado (~${selected.size_mb} MB) · ${selected.description || selected.file_name}`;
      els.btnInstallLocalStt.textContent = "Descargar modelo";
    }
  }

  function applySttConfigUI(sttConfig, sttHealth) {
    const preset = detectSttPreset(sttConfig);
    els.cfgSttPreset.value = preset;
    syncSttPanelVisibility();

    if (sttConfig) {
      els.cfgSttUrl.value = sttConfig.mode === "external" ? sttConfig.base_url || "" : "";
      els.cfgSttModel.value = sttConfig.model || "";

      const local = sttConfig.local;
      if (Array.isArray(local?.catalog) && local.catalog.length > 0) {
        localCatalog = local.catalog;
        els.cfgSttQuant.innerHTML = localCatalog
          .map((m) => {
            const mark = m.installed ? " [instalado]" : "";
            return `<option value="${escapeHtml(m.id)}">${escapeHtml(m.label)}${mark}</option>`;
          })
          .join("");
      }

      if (local?.active_model_id && localCatalog.some((m) => m.id === local.active_model_id)) {
        els.cfgSttQuant.value = local.active_model_id;
      } else {
        els.cfgSttQuant.value = "cohere-q5_k";
      }

      refreshLocalModelHint();
    }

    if (sttHealth?.ok) {
      els.sttHealthText.textContent = `STT listo (${sttHealth.backend || sttConfig?.model || "Cohere Nano"})`;
    } else if (sttConfig?.mode === "external") {
      els.sttHealthText.textContent = sttHealth?.error || "Configura URL, modelo y API Key para STT externo";
    } else if (sttConfig?.local?.all_installed) {
      els.sttHealthText.textContent = "Voz local detenida · guarda STT para iniciarla";
    } else {
      els.sttHealthText.textContent = "Modelo local pendiente de descarga";
    }
  }

  function updateSetupPrompts(sttConfig, sttHealth, llm) {
    const needsLocalStt = sttConfig?.mode === "local" && !sttConfig?.local?.all_installed && !sttHealth?.ok;
    const needsLlm = !llm?.configured;

    els.setupSttRow.classList.toggle("hidden", !needsLocalStt);
    els.setupLlmRow.classList.toggle("hidden", !needsLlm);
    els.setupPrompts.classList.toggle("hidden", !needsLocalStt && !needsLlm);

    if (needsLocalStt && sttConfig?.local) {
      const size = sttConfig.local.default_model_size_mb || 339;
      els.setupSttDesc.textContent = `¿Descargar el modelo de voz local por defecto (Cohere Transcribe 2 Nano Q5_K · ~${size} MB)? También puedes elegir Parakeet v3 o una API externa en Ajustes.`;
    }
  }

  function setDownloadProgress(visible, message = "", percent = 0) {
    const pct = Math.max(0, Math.min(100, Number(percent) || 0));
    els.inlineDownloadWrap.classList.toggle("hidden", !visible);
    els.sttDownloadWrap.classList.toggle("hidden", !visible);
    els.inlineDownloadMsg.textContent = message;
    els.sttDownloadMsg.textContent = message;
    els.inlineDownloadPct.textContent = `${pct}%`;
    els.sttDownloadPct.textContent = `${pct}%`;
    els.inlineDownloadFill.style.width = `${pct}%`;
    els.sttDownloadFill.style.width = `${pct}%`;
  }

  async function installDefaultLocalStt(explicitModelId = null) {
    const modelId = explicitModelId || els.cfgSttQuant.value || "cohere-q5_k";
    const selected = localCatalog.find((m) => m.id === modelId) || localCatalog[0];
    els.btnInstallLocalStt.disabled = true;
    els.btnPromptDownloadStt.disabled = true;
    setDownloadProgress(true, `Preparando ${selected?.file_name || modelId}...`, 2);

    try {
      const resp = await fetch("/api/stt/install-default", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ model_id: modelId }),
      });

      const reader = resp.body.getReader();
      const decoder = new TextDecoder();
      let buffer = "";

      while (true) {
        const { done, value } = await reader.read();
        if (done) break;
        buffer += decoder.decode(value, { stream: true });
        const lines = buffer.split("\n");
        buffer = lines.pop() || "";

        for (const line of lines) {
          if (!line.startsWith("data:")) continue;
          const evt = JSON.parse(line.slice(5).trim());
          if (evt.error) {
            showAlert(evt.error);
            setDownloadProgress(false);
          } else {
            setDownloadProgress(true, evt.message || "Descargando...", evt.percent ?? 0);
            if (evt.done) {
              if (evt.stt_config || evt.stt) {
                applySttConfigUI(evt.stt_config, evt.stt);
              }
              await refreshStatus();
              setTimeout(() => setDownloadProgress(false), 1200);
            }
          }
        }
      }
    } catch (err) {
      showAlert(`Error en descarga local: ${err}`);
      setDownloadProgress(false);
    } finally {
      els.btnInstallLocalStt.disabled = false;
      els.btnPromptDownloadStt.disabled = false;
    }
  }

  async function refreshAudioSources() {
    const res = await fetch("/api/audio/sources");
    const data = await res.json();

    const procOpts = ['<option value="">Automático (Teams Desktop o PWA)</option>'];
    (data.processes || []).forEach((p) => {
      const tag = p.category === "teams_pwa" ? " [Teams PWA]" : p.is_recommended ? " [Teams]" : "";
      procOpts.push(
        `<option value="${p.pid}" data-name="${escapeHtml(p.name)}">${escapeHtml(p.name)} (PID ${p.pid})${tag}</option>`
      );
    });
    els.cfgProcessSelect.innerHTML = procOpts.join("");

    const micOpts = ['<option value="">Micrófono predeterminado</option>'];
    const remOpts = ['<option value="">Ninguno</option>'];
    (data.devices || []).forEach((d) => {
      const opt = `<option value="${escapeHtml(d.id)}">${escapeHtml(d.name)}</option>`;
      if (d.kind === "monitor") {
        remOpts.push(opt);
      } else {
        micOpts.push(opt);
        remOpts.push(opt);
      }
    });
    els.cfgMicDevice.innerHTML = micOpts.join("");
    els.cfgRemoteDevice.innerHTML = remOpts.join("");
  }

  function buildCapturePayload(extra = {}) {
    const selectedOpt = els.cfgProcessSelect.selectedOptions[0];
    const targetPid = els.cfgProcessSelect.value ? Number(els.cfgProcessSelect.value) : null;
    const procName = selectedOpt?.dataset?.name || undefined;
    return {
      role: state.role,
      language: state.language,
      adr_dir: els.cfgAdrDir.value.trim() || undefined,
      remote_mode: els.cfgRemoteMode.value,
      process_name: procName,
      target_pid: targetPid,
      remote_device: els.cfgRemoteDevice.value,
      mic_device: els.cfgMicDevice.value,
      enable_mic: els.cfgEnableMic.checked,
      ...extra,
    };
  }

  async function startFreshMeeting(resumeMeetingId = null) {
    const payload = buildCapturePayload({
      title: getMeetingTitle(),
      meeting_id: resumeMeetingId,
    });

    const res = await fetch("/api/meetings/start", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(payload),
    });
    const data = await res.json();
    if (data.type === "meeting_start_failed") {
      updateCaptureUI(data.capture);
      await refreshMeetingsList();
      return;
    }

    const meeting = data.meeting;
    state.recordingMeetingId = meeting?.id || null;
    state.recordingMeetingTitle = meeting?.title || "";
    state.viewingMeetingId = meeting?.id || null;
    state.startedAt = Date.now() / 1000;
    if (meeting?.title) setMeetingTitle(meeting.title);
    syncMeetingQueryParam(state.viewingMeetingId);
    if (!resumeMeetingId || resumeMeetingId !== meeting?.id) {
      state.segments = [];
      state.insights = [];
      markHistorySeen();
      els.activeResponseSlot.innerHTML = "";
      renderTranscript(false);
      renderInsights(false);
      updateNotesPanels(meeting);
    }
    updateCaptureUI(data.capture);
    if (state.listening) {
      setInspectorOpen(true);
    }
    await refreshMeetingsList();
  }

  async function switchToNextSession(targetMeetingId = null, customTitle = "") {
    const payload = buildCapturePayload({
      title: customTitle,
      target_meeting_id: targetMeetingId,
      generate_minutes_previous: true,
    });

    const res = await fetch("/api/meetings/next", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(payload),
    });
    const data = await res.json();
    const meeting = data.meeting;
    state.recordingMeetingId = meeting?.id || null;
    state.recordingMeetingTitle = meeting?.title || "";
    state.startedAt = Date.now() / 1000;
    if (meeting?.id) {
      await loadMeeting(meeting.id, true);
    }
    updateCaptureUI(data.capture);
    if (state.listening) {
      setInspectorOpen(true);
    }
    await refreshMeetingsList();
  }

  let sessionToggleBusy = false;

  async function toggleSession() {
    if (sessionToggleBusy) return;
    sessionToggleBusy = true;
    els.btnToggleSession.disabled = true;
    try {
      if (state.listening) {
        if (state.recordingMeetingId && state.recordingMeetingId !== state.viewingMeetingId) {
          await switchToNextSession(state.viewingMeetingId, getMeetingTitle());
          return;
        }

        const res = await fetch("/api/meetings/stop", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ mark_completed: false }),
        });
        const data = await res.json();
        state.recordingMeetingId = null;
        updateCaptureUI(data.capture);
        await refreshMeetingsList();
        return;
      }

      // If viewing an existing empty draft session, record into it instead of duplicating.
      const resumeId = state.viewingMeetingId && state.segments.length === 0 ? state.viewingMeetingId : null;
      await startFreshMeeting(resumeId);
    } finally {
      sessionToggleBusy = false;
      els.btnToggleSession.disabled = false;
    }
  }

  async function runCopilotAction(action, userNote = "") {
    const targetMeetingId = state.viewingMeetingId;
    if (!targetMeetingId) {
      showAlert("Inicia o selecciona una reunión primero.");
      return;
    }
    if (state.streamingMeetings.has(targetMeetingId)) return;

    const isSummary = action === "rolling_summary";
    const isMinutes = action === "final_minutes";
    const isDocumentAction = isSummary || isMinutes;

    if (isMinutes) {
      setView("notes");
    } else {
      setView("live");
    }

    state.streamingMeetings.add(targetMeetingId);
    syncActionButtonsState();

    if (state.viewingMeetingId === targetMeetingId) {
      if (isSummary) {
        els.liveSummarySection.classList.remove("hidden");
        els.canvasEmpty.classList.add("hidden");
        els.rollingSummaryBody.classList.remove("muted-copy");
        els.rollingSummaryBody.innerHTML = '<p class="muted-copy">Actualizando notas de la reunión...</p>';
      } else if (isMinutes) {
        els.finalMinutesBody.classList.remove("muted-copy");
        els.finalMinutesBody.innerHTML = '<p class="muted-copy">Generando acta final...</p>';
      } else {
        els.copilotSection.classList.remove("hidden");
        els.canvasEmpty.classList.add("hidden");
        els.activeResponseSlot.innerHTML = buildEntryHtml(action, "", Date.now() / 1000, true, true);
      }
    }

    let accumulated = "";
    const activeBodyEl = () => els.activeResponseSlot.querySelector(".entry-body");

    try {
      const resp = await fetch("/api/copilot/action", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          action,
          user_note: userNote,
          meeting_id: targetMeetingId,
        }),
      });

      const reader = resp.body.getReader();
      const decoder = new TextDecoder();
      let buffer = "";

      while (true) {
        const { done, value } = await reader.read();
        if (done) break;
        buffer += decoder.decode(value, { stream: true });
        const lines = buffer.split("\n");
        buffer = lines.pop() || "";
        for (const line of lines) {
          if (!line.startsWith("data:")) continue;
          const payload = JSON.parse(line.slice(5).trim());
          if (payload.error) {
            showAlert(payload.error);
            if (state.viewingMeetingId === targetMeetingId && !isDocumentAction) {
              els.activeResponseSlot.innerHTML = "";
            }
          } else if (payload.token) {
            accumulated += payload.token;
            if (state.viewingMeetingId === targetMeetingId) {
              if (isSummary) {
                currentSummaryMarkdown = accumulated;
                els.rollingSummaryBody.classList.remove("muted-copy");
                els.rollingSummaryBody.innerHTML = renderRichText(accumulated);
              } else if (isMinutes) {
                currentMinutesMarkdown = accumulated;
                els.finalMinutesBody.classList.remove("muted-copy");
                els.finalMinutesBody.innerHTML = renderRichText(accumulated);
                els.btnCopyMinutes.classList.remove("hidden");
              } else {
                const bodyEl = activeBodyEl();
                if (bodyEl) {
                  bodyEl.innerHTML = renderRichText(accumulated);
                } else {
                  els.activeResponseSlot.innerHTML = buildEntryHtml(action, accumulated, Date.now() / 1000, true, false);
                }
              }
            }
          }
        }
      }

      if (state.viewingMeetingId === targetMeetingId && !isDocumentAction) {
        els.activeResponseSlot.innerHTML = "";
      }
    } catch (err) {
      showAlert(String(err));
      if (state.viewingMeetingId === targetMeetingId && !isDocumentAction) {
        els.activeResponseSlot.innerHTML = "";
      }
    } finally {
      state.streamingMeetings.delete(targetMeetingId);
      if (state.viewingMeetingId === targetMeetingId) {
        renderInsights();
        syncActionButtonsState();
      }
    }
  }

  function connectWebSocket() {
    const proto = location.protocol === "https:" ? "wss:" : "ws:";
    const ws = new WebSocket(`${proto}//${location.host}/ws`);
    state.ws = ws;

    ws.onmessage = async (evt) => {
      const msg = JSON.parse(evt.data);
      const msgMid = msg.meeting_id || msg.segment?.meeting_id || msg.insight?.meeting_id || msg.meeting?.id;

      if (msg.type === "transcript" && msg.segment) {
        if (!state.viewingMeetingId) {
          state.viewingMeetingId = msgMid;
          syncMeetingQueryParam(msgMid);
        }
        if (msgMid === state.viewingMeetingId) {
          state.segments.push(msg.segment);
          renderTranscript(true);
        } else if (msgMid) {
          state.unreadByMeeting[msgMid] = (state.unreadByMeeting[msgMid] || 0) + 1;
          renderMeetings();
        }
        syncSessionControls();
      } else if (msg.type === "insight" && msg.insight) {
        if (msgMid === state.viewingMeetingId) {
          if (msg.insight.kind === "final_minutes") {
            currentMinutesMarkdown = msg.insight.content;
            els.finalMinutesBody.classList.remove("muted-copy");
            els.finalMinutesBody.innerHTML = renderRichText(msg.insight.content);
            els.btnCopyMinutes.classList.remove("hidden");
            syncActionButtonsState();
          } else if (msg.insight.kind === "rolling_summary") {
            currentSummaryMarkdown = msg.insight.content;
            els.rollingSummaryBody.classList.remove("muted-copy");
            els.rollingSummaryBody.innerHTML = renderRichText(msg.insight.content);
            syncLiveEmptyState();
          } else {
            state.insights.unshift(msg.insight);
            renderInsights(true);
          }
        }
      } else if (msg.type === "rolling_summary" && msg.content) {
        if (msgMid === state.viewingMeetingId) {
          currentSummaryMarkdown = msg.content;
          els.rollingSummaryBody.classList.remove("muted-copy");
          els.rollingSummaryBody.innerHTML = renderRichText(msg.content);
          syncLiveEmptyState();
        }
      } else if (msg.type === "meeting_started" && msg.meeting) {
        state.recordingMeetingId = msg.meeting.id;
        state.recordingMeetingTitle = msg.meeting.title;
        updateCaptureUI(msg.capture);
        await refreshMeetingsList();
      } else if (msg.type === "meeting_stopped") {
        state.recordingMeetingId = null;
        updateCaptureUI(msg.capture);
        await refreshMeetingsList();
      } else if (msg.type === "meeting_created") {
        await refreshMeetingsList();
      } else if (msg.type === "meeting_deleted") {
        await refreshMeetingsList();
        if (msgMid && msgMid === state.viewingMeetingId) {
          if (state.meetings.length > 0) {
            await loadMeeting(state.meetings[0].id, true);
          } else {
            state.viewingMeetingId = null;
            state.segments = [];
            state.insights = [];
            setMeetingTitle("Nueva reunión de Teams");
            syncMeetingQueryParam(null);
            renderTranscript(false);
            renderInsights(false);
            updateNotesPanels(null);
            syncSessionControls();
          }
        }
      } else if (msg.type === "background_job" && msgMid) {
        if (msg.status === "running") {
          state.backgroundJobs.add(msgMid);
        } else {
          state.backgroundJobs.delete(msgMid);
          if (msg.status === "done" && msgMid === state.viewingMeetingId) {
            await loadMeeting(msgMid, false);
          }
        }
        renderMeetings();
      } else if (msg.type === "stt_error") {
        showAlert(`Error de transcripción: ${msg.error}`);
      } else if (msg.type === "adrs_reloaded") {
        renderAdrs(msg.adrs || []);
      }
    };

    ws.onclose = () => {
      if (!state.isClosing) {
        setTimeout(connectWebSocket, 2500);
      }
    };
  }

  window.addEventListener("pagehide", () => {
    state.isClosing = true;
    try {
      state.ws?.close(1000, "window-closed");
    } catch {
      // Ignore close race.
    }
  });

  function applyTheme(theme) {
    document.documentElement.dataset.theme = theme;
    const isDark = theme === "dark";
    els.btnTheme.setAttribute("aria-pressed", String(isDark));
    els.themeIcon.innerHTML = isDark
      ? '<circle cx="12" cy="12" r="4"/><path d="M12 2v2m0 16v2M4.93 4.93l1.41 1.41m11.32 11.32 1.41 1.41M2 12h2m16 0h2M4.93 19.07l1.41-1.41m11.32-11.32 1.41-1.41"/>'
      : '<path d="M21 12.79A9 9 0 1 1 11.21 3a7 7 0 0 0 9.79 9.79Z"/>';
  }

  // Event bindings
  els.btnOpenSidebar.addEventListener("click", () => {
    if (window.innerWidth <= 960) {
      els.frame.classList.toggle("sidebar-open");
    } else {
      els.frame.classList.toggle("sidebar-collapsed");
    }
  });

  els.btnCloseSidebar.addEventListener("click", () => {
    els.frame.classList.remove("sidebar-open");
  });

  els.btnToggleTranscript.addEventListener("click", () => {
    setInspectorOpen(!els.frame.classList.contains("inspector-open"));
  });

  els.btnCloseInspector.addEventListener("click", () => setInspectorOpen(false));

  document.querySelectorAll(".ghost-tab").forEach((tab) => {
    tab.addEventListener("click", () => setView(tab.dataset.view));
  });

  els.btnNewMeeting.addEventListener("click", async () => {
    // If already viewing an empty non-recording session, just focus its title instead of creating duplicates.
    if (
      state.viewingMeetingId &&
      state.viewingMeetingId !== state.recordingMeetingId &&
      state.segments.length === 0 &&
      state.insights.length === 0
    ) {
      els.meetingTitleInput.focus();
      els.frame.classList.remove("sidebar-open");
      return;
    }

    const defaultTitle = `Reunión ${new Date().toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" })}`;
    const res = await fetch("/api/meetings", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        title: defaultTitle,
        role: state.role,
        language: state.language,
      }),
    });
    const data = await res.json();
    if (data.meeting?.id) {
      await loadMeeting(data.meeting.id, true);
      await refreshMeetingsList();
      els.meetingTitleInput.focus();
    }
    els.frame.classList.remove("sidebar-open");
  });

  els.btnNextSession.addEventListener("click", async () => {
    els.btnNextSession.disabled = true;
    try {
      await switchToNextSession(null, "");
    } finally {
      els.btnNextSession.disabled = false;
    }
  });

  els.btnJumpLive.addEventListener("click", async () => {
    if (state.recordingMeetingId) {
      await loadMeeting(state.recordingMeetingId, true);
    }
  });

  els.btnPopoutMeeting.addEventListener("click", () => {
    if (!state.viewingMeetingId) return;
    const url = `${location.origin}/?meeting=${encodeURIComponent(state.viewingMeetingId)}`;
    window.open(url, "_blank", "noopener,width=980,height=740");
  });

  els.meetingTitleInput.addEventListener("keydown", (e) => {
    if (e.key === "Enter") {
      e.preventDefault();
      els.meetingTitleInput.blur();
    }
  });

  els.meetingTitleInput.addEventListener("blur", async () => {
    const title = getMeetingTitle();
    if (!state.viewingMeetingId || !title) return;
    await fetch(`/api/meetings/${encodeURIComponent(state.viewingMeetingId)}`, {
      method: "PATCH",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ title }),
    });
    if (state.viewingMeetingId === state.recordingMeetingId) {
      state.recordingMeetingTitle = title;
    }
    await refreshMeetingsList();
  });

  [els.roleTranscriber, els.roleParticipant].forEach((btn) => {
    btn.addEventListener("click", async () => {
      const role = btn.dataset.role;
      state.role = role;
      updateRoleUI();
      await fetch("/api/role", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ role }),
      });
    });
  });

  els.langSelect.addEventListener("change", async () => {
    state.language = els.langSelect.value;
    await fetch("/api/language", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ language: state.language }),
    });
  });

  els.btnToggleSession.addEventListener("click", toggleSession);
  els.transcriptSearch.addEventListener("input", renderTranscript);

  els.manualForm.addEventListener("submit", async (e) => {
    e.preventDefault();
    const text = els.manualText.value.trim();
    if (!text) return;
    els.manualText.value = "";
    const res = await fetch("/api/transcript/manual", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        speaker: els.manualSpeaker.value,
        text,
        meeting_id: state.viewingMeetingId,
      }),
    });
    const data = await res.json();
    if (data.segment) {
      if (!state.viewingMeetingId) {
        state.viewingMeetingId = data.segment.meeting_id;
        syncMeetingQueryParam(state.viewingMeetingId);
      }
      syncSessionControls();
      await refreshMeetingsList();
    }
  });

  document.addEventListener("click", async (e) => {
    const actionEl = e.target.closest("[data-action]");
    if (actionEl) {
      runCopilotAction(actionEl.dataset.action);
      return;
    }

    const adrBtn = e.target.closest("[data-adr-id]");
    if (adrBtn) {
      openAdrViewer(adrBtn.dataset.adrId);
      return;
    }

    const delBtn = e.target.closest("[data-delete-meeting-id]");
    if (delBtn) {
      e.stopPropagation();
      const targetId = delBtn.dataset.deleteMeetingId;
      const res = await fetch(`/api/meetings/${encodeURIComponent(targetId)}`, { method: "DELETE" });
      if (res.ok) {
        await refreshMeetingsList();
        if (targetId === state.viewingMeetingId) {
          if (state.meetings.length > 0) {
            await loadMeeting(state.meetings[0].id, true);
          } else {
            state.viewingMeetingId = null;
            state.segments = [];
            state.insights = [];
            setMeetingTitle("Nueva reunión de Teams");
            syncMeetingQueryParam(null);
            renderTranscript(false);
            renderInsights(false);
            updateNotesPanels(null);
            syncSessionControls();
          }
        }
      }
      return;
    }

    const meetBtn = e.target.closest("[data-meeting-id]");
    if (meetBtn) {
      loadMeeting(meetBtn.dataset.meetingId);
      return;
    }

    const copyBtn = e.target.closest(".entry-copy-btn");
    if (copyBtn) {
      await navigator.clipboard.writeText(copyBtn.dataset.copyText || "");
      copyBtn.textContent = "Copiado";
      setTimeout(() => (copyBtn.textContent = "Copiar"), 1400);
    }
  });

  els.customAskForm.addEventListener("submit", (e) => {
    e.preventDefault();
    const note = els.customAskInput.value.trim();
    if (!note) return;
    els.customAskInput.value = "";
    runCopilotAction("custom", note);
  });

  els.btnCopySummary.addEventListener("click", async () => {
    if (!currentSummaryMarkdown) return;
    await navigator.clipboard.writeText(currentSummaryMarkdown);
    els.btnCopySummary.textContent = "Copiado";
    setTimeout(() => (els.btnCopySummary.textContent = "Copiar"), 1400);
  });

  els.btnCopyMinutes.addEventListener("click", async () => {
    if (!currentMinutesMarkdown) return;
    await navigator.clipboard.writeText(currentMinutesMarkdown);
    els.btnCopyMinutes.textContent = "Copiado";
    setTimeout(() => (els.btnCopyMinutes.textContent = "Copiar"), 1400);
  });

  els.btnExport.addEventListener("click", () => {
    if (!state.viewingMeetingId) return;
    window.location.href = `/api/meetings/${state.viewingMeetingId}/export`;
  });

  const SETTINGS_META = {
    audio: {
      title: "Audio de Microsoft Teams",
      desc: "Captura por proceso para Teams Desktop y Teams PWA, más tu micrófono local.",
    },
    stt: {
      title: "Transcripción de voz (STT)",
      desc: "Usa modelos locales en CrispASR (Cohere Nano o Parakeet v3) o una API OpenAI-compatible.",
    },
    llm: {
      title: "Proveedor de IA (LLM)",
      desc: "Conecta OpenCode, Mistral, OpenAI, DeepSeek u Ollama. La configuración se guarda en .env.",
    },
    adrs: {
      title: "Decisiones de arquitectura (ADRs)",
      desc: "Documentos Markdown cargados en modo Participant para rebatir y auditar propuestas.",
    },
  };

  function setSettingsTab(tabKey) {
    const key = SETTINGS_META[tabKey] ? tabKey : "audio";
    document.querySelectorAll("[data-settings-tab]").forEach((btn) => {
      const active = btn.dataset.settingsTab === key;
      btn.classList.toggle("active", active);
      btn.setAttribute("aria-selected", String(active));
    });
    document.querySelectorAll("[data-settings-panel]").forEach((panel) => {
      panel.classList.toggle("active", panel.dataset.settingsPanel === key);
    });
    const meta = SETTINGS_META[key];
    if (meta) {
      els.settingsPanelTitle.textContent = meta.title;
      els.settingsPanelDesc.textContent = meta.desc;
    }
  }

  document.querySelectorAll("[data-settings-tab]").forEach((btn) => {
    btn.addEventListener("click", () => setSettingsTab(btn.dataset.settingsTab));
  });

  async function openSettings(focusSection = null) {
    setSettingsTab(focusSection || "audio");
    await refreshAudioSources();
    els.settingsDialog.showModal();
    const activeTabBtn = els.settingsDialog.querySelector(".settings-tab.active");
    if (activeTabBtn) activeTabBtn.focus({ preventScroll: true });
  }

  els.btnSettings.addEventListener("click", () => openSettings());
  els.llmBadge.addEventListener("click", () => openSettings("llm"));
  els.btnPromptConfigLlm.addEventListener("click", () => openSettings("llm"));
  els.btnPromptDownloadStt.addEventListener("click", () => installDefaultLocalStt("cohere-q5_k"));
  els.btnPromptExternalStt.addEventListener("click", async () => {
    els.cfgSttPreset.value = "openai";
    els.cfgSttUrl.value = STT_PRESETS.openai.url;
    els.cfgSttModel.value = STT_PRESETS.openai.model;
    syncSttPanelVisibility();
    await openSettings("stt");
  });

  els.cfgSttPreset.addEventListener("change", () => {
    const preset = STT_PRESETS[els.cfgSttPreset.value];
    syncSttPanelVisibility();
    if (preset && preset.mode === "external" && preset.url) {
      els.cfgSttUrl.value = preset.url;
      els.cfgSttModel.value = preset.model;
    }
  });

  els.cfgSttQuant.addEventListener("change", refreshLocalModelHint);

  els.btnInstallLocalStt.addEventListener("click", () => installDefaultLocalStt());

  els.btnSaveStt.addEventListener("click", async () => {
    const isLocal = els.cfgSttPreset.value === "local";
    const selected = getSelectedLocalModel();
    const localModelFile = selected?.file_name || "cohere-transcribe-2-nano-q5_k.gguf";
    const body = isLocal
      ? {
          mode: "local",
          base_url: "http://127.0.0.1:8081",
          model: localModelFile,
          model_path: `./models/${localModelFile}`,
        }
      : {
          mode: "external",
          base_url: els.cfgSttUrl.value.trim(),
          model: els.cfgSttModel.value.trim(),
          api_key: els.cfgSttKey.value.trim() || null,
        };

    els.btnSaveStt.disabled = true;
    try {
      const res = await fetch("/api/settings/stt", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(body),
      });
      const data = await res.json();
      els.cfgSttKey.value = "";
      applySttConfigUI(data.stt_config, data.stt);
      await refreshStatus();
    } finally {
      els.btnSaveStt.disabled = false;
    }
  });

  els.cfgLlmPreset.addEventListener("change", () => {
    const preset = LLM_PRESETS[els.cfgLlmPreset.value];
    if (preset && preset.url) {
      els.cfgLlmUrl.value = preset.url;
      els.cfgLlmModel.value = preset.model;
    }
  });

  els.btnCloseSettings.addEventListener("click", () => els.settingsDialog.close());
  els.btnCloseAdr.addEventListener("click", () => els.adrDialog.close());
  els.btnRefreshAudio.addEventListener("click", refreshAudioSources);

  els.btnReloadAdrs.addEventListener("click", async () => {
    const res = await fetch("/api/adrs/reload", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ adr_dir: els.cfgAdrDir.value.trim() }),
    });
    const data = await res.json();
    renderAdrs(data.adrs || []);
  });

  els.btnSaveLlm.addEventListener("click", async () => {
    els.btnSaveLlm.disabled = true;
    try {
      const res = await fetch("/api/settings/llm", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          base_url: els.cfgLlmUrl.value.trim(),
          model: els.cfgLlmModel.value.trim(),
          deep_model: els.cfgLlmDeepModel.value.trim(),
          api_key: els.cfgLlmKey.value.trim() || null,
        }),
      });
      const data = await res.json();
      els.cfgLlmKey.value = "";
      els.llmDot.classList.toggle("ok", Boolean(data.configured));
      els.llmBadgeText.textContent = data.configured ? data.model : "Conectar modelo";
      els.llmSaveStatus.textContent = data.configured
        ? `Guardado en .env · ${data.model}`
        : "Guardado · falta API Key";
      await refreshStatus();
    } finally {
      els.btnSaveLlm.disabled = false;
    }
  });

  els.btnTheme.addEventListener("click", () => {
    const next = document.documentElement.dataset.theme === "dark" ? "light" : "dark";
    applyTheme(next);
    localStorage.setItem("tc-theme", next);
  });

  const params = new URLSearchParams(location.search);
  const queryTheme = params.get("theme");
  const savedTheme = localStorage.getItem("tc-theme");
  const systemDark = window.matchMedia && window.matchMedia("(prefers-color-scheme: dark)").matches;
  const initialTheme =
    queryTheme === "dark" || queryTheme === "light"
      ? queryTheme
      : savedTheme === "dark" || savedTheme === "light"
        ? savedTheme
        : systemDark
          ? "dark"
          : "light";
  applyTheme(initialTheme);

  function initLaunchSplash() {
    const splash = document.getElementById("launch-splash");
    if (!splash) return;
    const reduced = window.matchMedia && window.matchMedia("(prefers-reduced-motion: reduce)").matches;
    if (reduced) {
      splash.remove();
      return;
    }
    setTimeout(() => {
      splash.classList.add("is-leaving");
      setTimeout(() => splash.remove(), 250);
    }, 460);
  }
  initLaunchSplash();

  // Support ?inspector=1 and ?settings=audio|stt|llm|adrs query params
  if (params.get("inspector") === "1") {
    setInspectorOpen(true);
  }

  window.addEventListener("keydown", (e) => {
    const map = {
      F1: "rebut",
      F2: "draft_message",
      F3: "rolling_summary",
      F5: "final_minutes",
    };
    const action = map[e.key];
    if (!action) return;
    if (state.role === "transcriber" && action === "rebut") return;
    e.preventDefault();
    runCopilotAction(action);
  });

  const initialSettingsTab = params.get("settings");
  if (initialSettingsTab) {
    refreshStatus().then(() => {
      openSettings(initialSettingsTab);
      connectWebSocket();
    });
  } else {
    refreshStatus().then(connectWebSocket);
  }
})();
