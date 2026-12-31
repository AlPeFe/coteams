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
    onlyImportant: false,
    editingSpeakerSegId: null,
    editingMinutes: false,
    currentHeatmap: null,
    fullTranscriptMarkdown: "",
    fullTranscriptTitle: "",
    selectedContextText: "",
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
    viewHeatmap: $("view-heatmap"),
    canvasEmpty: $("canvas-empty"),
    copilotHeading: $("copilot-heading"),
    userNotesEditor: $("user-notes-editor"),
    userNotesStatus: $("user-notes-status"),
    liveSummarySection: $("live-summary-section"),
    copilotSection: $("copilot-section"),
    btnCopySummary: $("btn-copy-summary"),
    btnCopyMinutes: $("btn-copy-minutes"),
    btnGenerateMinutes: $("btn-generate-minutes"),
    btnToggleMinutesEdit: $("btn-toggle-minutes-edit"),
    btnFullTranscript: $("btn-full-transcript"),
    minutesSaveStatus: $("minutes-save-status"),
    finalMinutesEditWrap: $("final-minutes-edit-wrap"),
    finalMinutesEditor: $("final-minutes-editor"),
    activeResponseSlot: $("active-response-slot"),
    insightsFeed: $("insights-feed"),
    rollingSummaryBody: $("rolling-summary-body"),
    finalMinutesBody: $("final-minutes-body"),

    btnGenerateHeatmap: $("btn-generate-heatmap"),
    heatmapEmpty: $("heatmap-empty"),
    heatmapContent: $("heatmap-content"),
    heatmapSummary: $("heatmap-summary"),
    heatmapTimelineSection: $("heatmap-timeline-section"),
    heatmapUpdatedAt: $("heatmap-updated-at"),
    heatmapTimeline: $("heatmap-timeline"),
    heatmapTopicsCount: $("heatmap-topics-count"),
    heatmapTopics: $("heatmap-topics"),

    btnQuickContext: $("btn-quick-context"),
    selectionPopover: $("selection-popover"),
    btnSelectionContext: $("btn-selection-context"),

    customAskForm: $("custom-ask-form"),
    customAskInput: $("custom-ask-input"),
    pillSendBtn: document.querySelector(".pill-send"),

    segmentCount: $("segment-count"),
    transcriptSearch: $("transcript-search"),
    btnFilterImportant: $("btn-filter-important"),
    filterImportantLabel: $("filter-important-label"),
    btnIdentifySpeakers: $("btn-identify-speakers"),
    identifySpeakersLabel: $("identify-speakers-label"),
    inspectorStatusBar: $("inspector-status-bar"),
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

    transcriptDialog: $("transcript-dialog"),
    transcriptModalTitle: $("transcript-modal-title"),
    transcriptModalMeta: $("transcript-modal-meta"),
    transcriptModalContent: $("transcript-modal-content"),
    btnCopyFullTranscript: $("btn-copy-full-transcript"),
    btnDownloadFullTranscript: $("btn-download-full-transcript"),
    btnCloseTranscriptModal: $("btn-close-transcript-modal"),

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
    explain_context: "Contexto IA",
    rebut: "Contraste con ADRs",
    opinion: "Opinión técnica",
    adr_check: "Auditoría ADR",
    draft_message: "Borrador para Teams",
    rolling_summary: "Resumen de la reunión",
    final_minutes: "Borrador y acta",
    custom: "Consulta",
  };

  const HEAT_CATEGORY_LABELS = {
    decision: "Decisión",
    risk: "Riesgo",
    action: "Acción",
    adr: "ADR",
    context: "Contexto",
  };

  let currentSummaryMarkdown = "";
  let currentMinutesMarkdown = "";
  let currentUserNotes = "";
  let userNotesTimer = null;
  let minutesSaveTimer = null;
  let inspectorStatusTimer = null;
  let creatingDraftPromise = null;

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

  function showInspectorStatus(msg) {
    if (inspectorStatusTimer) {
      clearTimeout(inspectorStatusTimer);
      inspectorStatusTimer = null;
    }
    if (!msg) {
      els.inspectorStatusBar.classList.add("hidden");
      els.inspectorStatusBar.textContent = "";
      return;
    }
    els.inspectorStatusBar.textContent = msg;
    els.inspectorStatusBar.classList.remove("hidden");
    inspectorStatusTimer = setTimeout(() => {
      els.inspectorStatusBar.classList.add("hidden");
    }, 5000);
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

  function autoResizeTextarea(el) {
    if (!el) return;
    el.style.height = "auto";
    el.style.height = `${Math.max(68, el.scrollHeight)}px`;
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

  function syncActionButtonsState() {
    const busy = Boolean(state.viewingMeetingId && state.streamingMeetings.has(state.viewingMeetingId));
    document.querySelectorAll("[data-action]").forEach((btn) => {
      btn.disabled = busy;
    });
    if (els.btnQuickContext) {
      els.btnQuickContext.disabled = busy;
    }
    if (els.pillSendBtn) {
      els.pillSendBtn.disabled = busy;
    }
    if (els.btnGenerateMinutes) {
      els.btnGenerateMinutes.textContent = busy
        ? "Generando..."
        : currentMinutesMarkdown
          ? "Regenerar borrador"
          : "Generar borrador";
    }
    if (els.btnFullTranscript) {
      els.btnFullTranscript.disabled = !state.viewingMeetingId;
    }
    if (els.btnIdentifySpeakers) {
      els.btnIdentifySpeakers.disabled = !state.viewingMeetingId || state.segments.length === 0;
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

    syncActionButtonsState();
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
    const valid = viewName === "notes" || viewName === "heatmap" ? viewName : "live";
    state.activeView = valid;
    hideSelectionPopover();
    document.querySelectorAll(".ghost-tab").forEach((t) => {
      const active = t.dataset.view === valid;
      t.classList.toggle("active", active);
      t.setAttribute("aria-selected", String(active));
    });
    els.viewLive.classList.toggle("active", valid === "live");
    els.viewNotes.classList.toggle("active", valid === "notes");
    els.viewHeatmap.classList.toggle("active", valid === "heatmap");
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
      ? "Listo para escuchar Microsoft Teams (Desktop o PWA) con contexto de ADRs. Pulsa Escuchar abajo o escribe tus notas arriba."
      : "Modo Transcriber · organizador neutro de reuniones (Desktop o PWA). Pulsa Escuchar abajo o escribe tus notas arriba.";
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

  function syncImportantFilterUI() {
    const importantCount = state.segments.filter((s) => Boolean(s.is_important)).length;
    els.btnFilterImportant.setAttribute("aria-pressed", String(state.onlyImportant));
    els.filterImportantLabel.textContent =
      importantCount > 0 ? `Solo importantes (${importantCount})` : "Solo importantes";
  }

  function renderTranscript(animateNew = false, preserveScroll = false) {
    const prevScrollTop = els.transcriptList.scrollTop;
    const query = els.transcriptSearch.value.trim().toLowerCase();
    const filtered = state.segments.filter((s) => {
      if (state.onlyImportant && !s.is_important) return false;
      if (!query) return true;
      return (
        s.text.toLowerCase().includes(query) ||
        s.speaker.toLowerCase().includes(query)
      );
    });

    els.segmentCount.textContent = String(state.segments.length);
    syncImportantFilterUI();
    syncActionButtonsState();

    if (!filtered.length) {
      if (state.onlyImportant) {
        els.transcriptList.innerHTML =
          '<p class="inspector-empty">No hay intervenciones marcadas como importantes.</p>';
      } else if (query) {
        els.transcriptList.innerHTML = '<p class="inspector-empty">Sin coincidencias.</p>';
      } else {
        els.transcriptList.innerHTML =
          '<p class="inspector-empty">El audio de Teams aparecerá aquí separando Otros y Yo.</p>';
      }
      return;
    }

    let prevSpeaker = null;
    let prevTs = 0;

    els.transcriptList.innerHTML = filtered
      .map((seg, idx) => {
        const key = segmentKey(seg, idx);
        const isNew = animateNew && !state.seenSegmentIds.has(key);
        state.seenSegmentIds.add(key);
        const isMe = seg.speaker.toLowerCase() === "yo" || seg.channel === "local";
        const isImportant = Boolean(seg.is_important);
        const isGrouped = prevSpeaker === seg.speaker && Math.abs(seg.timestamp - prevTs) <= 60;
        prevSpeaker = seg.speaker;
        prevTs = seg.timestamp;

        const isRenaming = state.editingSpeakerSegId !== null && String(state.editingSpeakerSegId) === String(seg.id);
        const renameHtml = isRenaming
          ? `
            <form class="speaker-rename-form" data-rename-seg-id="${escapeHtml(seg.id)}" data-old-speaker="${escapeHtml(seg.speaker)}">
              <label class="sr-only" for="rename-input-${escapeHtml(seg.id)}">Nuevo nombre del hablante</label>
              <input id="rename-input-${escapeHtml(seg.id)}" class="speaker-rename-input" type="text" value="${escapeHtml(seg.speaker)}" autocomplete="off" />
              <div class="speaker-rename-actions">
                <button type="button" class="rename-mini-btn" data-rename-cancel="true">Cancelar</button>
                <button type="button" class="rename-mini-btn" data-rename-scope="single">Solo esta</button>
                <button type="submit" class="rename-mini-btn is-primary" data-rename-scope="all">Todas</button>
              </div>
            </form>`
          : "";

        return `
          <div class="seg-row ${isMe ? "is-me" : ""} ${isImportant ? "is-important" : ""} ${isGrouped ? "is-grouped" : ""} ${isNew ? "is-entering" : ""}" data-segment-id="${escapeHtml(seg.id)}">
            <div class="seg-head">
              <div class="seg-meta-left">
                <button type="button" class="seg-speaker-btn" data-edit-speaker-id="${escapeHtml(seg.id)}" title="Renombrar hablante">${escapeHtml(seg.speaker)}</button>
                <span class="seg-time">${formatTime(seg.timestamp)}</span>
              </div>
              <div class="seg-actions">
                <button type="button" class="seg-action-btn" data-seg-context-id="${escapeHtml(seg.id)}" title="Pedir contexto IA sobre este fragmento" aria-label="Contexto IA">
                  <svg class="icon icon-sm" viewBox="0 0 24 24" aria-hidden="true">
                    <path d="M12 5v14M5 12h14" />
                  </svg>
                </button>
                <button type="button" class="seg-action-btn ${isImportant ? "is-starred" : ""}" data-seg-star-id="${escapeHtml(seg.id)}" aria-pressed="${isImportant}" title="${isImportant ? "Quitar destacado" : "Marcar como importante"}" aria-label="${isImportant ? "Quitar destacado" : "Marcar como importante"}">
                  <svg class="icon icon-sm icon-star" viewBox="0 0 24 24" aria-hidden="true">
                    <polygon points="12 2.5 15.09 8.76 22 9.77 17 14.64 18.18 21.52 12 18.27 5.82 21.52 7 14.64 2 9.77 8.91 8.76 12 2.5" />
                  </svg>
                </button>
              </div>
            </div>
            <div class="seg-body">${escapeHtml(seg.text)}</div>
            ${renameHtml}
          </div>`;
      })
      .join("");

    if (preserveScroll) {
      els.transcriptList.scrollTop = prevScrollTop;
    } else if (!state.editingSpeakerSegId) {
      els.transcriptList.scrollTop = els.transcriptList.scrollHeight;
    }

    if (state.editingSpeakerSegId !== null) {
      const input = document.getElementById(`rename-input-${state.editingSpeakerSegId}`);
      if (input) {
        input.focus();
        input.select();
      }
    }
  }

  function buildEntryHtml(kind, content, timestamp, isStreaming = false, isEntering = false, promptNote = "") {
    const label = ACTION_LABELS[kind] || kind;
    const timeStr = isStreaming ? "generando..." : formatTime(timestamp);
    const trimmedNote = String(promptNote || "").trim();
    const notePreview =
      trimmedNote && (kind === "explain_context" || kind === "custom")
        ? `<p class="entry-prompt-ref">«${escapeHtml(trimmedNote.length > 140 ? `${trimmedNote.slice(0, 140)}…` : trimmedNote)}»</p>`
        : "";
    return `
      <article class="entry ${isEntering ? "is-entering" : ""}">
        <div class="entry-head">
          <span class="entry-label"><strong>${escapeHtml(label)}</strong> · ${escapeHtml(timeStr)}</span>
          <button type="button" class="entry-copy-btn" data-copy-text="${escapeHtml(content)}" ${isStreaming ? "disabled" : ""}>Copiar</button>
        </div>
        ${notePreview}
        <div class="entry-body md-prose">${content ? renderRichText(content) : '<p class="muted-copy">Analizando...</p>'}</div>
      </article>`;
  }

  function syncLiveEmptyState() {
    const copilotItems = state.insights.filter(
      (ins) => ins.kind !== "rolling_summary" && ins.kind !== "final_minutes"
    );
    const hasSummary = Boolean(currentSummaryMarkdown);
    const hasCopilot = copilotItems.length > 0 || Boolean(els.activeResponseSlot.innerHTML.trim());
    const hasNotes = Boolean((els.userNotesEditor.value || "").trim());
    els.liveSummarySection.classList.toggle("hidden", !hasSummary);
    els.copilotSection.classList.toggle("hidden", !hasCopilot);
    els.canvasEmpty.classList.toggle("hidden", hasSummary || hasCopilot || hasNotes || state.segments.length > 0);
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
        return buildEntryHtml(ins.kind, ins.content, ins.created_at, false, isNew, ins.prompt_note);
      })
      .join("");
    syncLiveEmptyState();
    syncActionButtonsState();
  }

  function setMinutesEditMode(editing) {
    state.editingMinutes = Boolean(editing);
    els.finalMinutesBody.classList.toggle("hidden", state.editingMinutes);
    els.finalMinutesEditWrap.classList.toggle("hidden", !state.editingMinutes);
    els.btnToggleMinutesEdit.textContent = state.editingMinutes ? "Vista previa" : "Editar";
    if (state.editingMinutes) {
      els.finalMinutesEditor.value = currentMinutesMarkdown || "";
      els.finalMinutesEditor.focus();
    } else {
      updateMinutesPreviewDom();
    }
  }

  function updateMinutesPreviewDom() {
    if (currentMinutesMarkdown) {
      els.finalMinutesBody.classList.remove("muted-copy");
      els.finalMinutesBody.innerHTML = renderRichText(currentMinutesMarkdown);
      els.btnCopyMinutes.classList.remove("hidden");
    } else {
      els.finalMinutesBody.classList.add("muted-copy");
      els.finalMinutesBody.textContent =
        "Pulsa «Generar borrador» (F5) al terminar para obtener un documento ordenado con decisiones, responsables e impacto en ADRs, o pulsa «Editar» para escribirlo tú mismo.";
      els.btnCopyMinutes.classList.add("hidden");
    }
  }

  function getIntensityTier(score) {
    const val = Number(score) || 0;
    if (val >= 75) return "high";
    if (val >= 45) return "mid";
    return "low";
  }

  function parseHeatmapJson(raw) {
    if (!raw) return null;
    if (typeof raw === "object") return raw;
    try {
      const parsed = JSON.parse(raw);
      return parsed && typeof parsed === "object" ? parsed : null;
    } catch {
      return null;
    }
  }

  function renderHeatmap(heatmap) {
    state.currentHeatmap = heatmap || null;
    const topics = Array.isArray(heatmap?.topics) ? [...heatmap.topics] : [];
    const timeline = Array.isArray(heatmap?.timeline) ? heatmap.timeline : [];
    const hasData = Boolean(heatmap && (heatmap.summary || topics.length > 0 || timeline.length > 0));

    els.heatmapEmpty.classList.toggle("hidden", hasData);
    els.heatmapContent.classList.toggle("hidden", !hasData);
    els.btnGenerateHeatmap.textContent = hasData ? "Actualizar mapa" : "Generar mapa de calor";

    if (!hasData) {
      return;
    }

    els.heatmapSummary.textContent =
      heatmap.summary || "Resumen de intensidad calculado a partir de las intervenciones y notas.";

    if (heatmap.generated_at) {
      els.heatmapUpdatedAt.textContent = `Actualizado ${formatTime(heatmap.generated_at)}`;
    } else {
      els.heatmapUpdatedAt.textContent = "";
    }

    if (timeline.length > 0) {
      els.heatmapTimelineSection.classList.remove("hidden");
      els.heatmapTimeline.innerHTML = timeline
        .map((slot) => {
          const pct = Math.max(8, Math.min(100, Math.round(Number(slot.intensity) || 0)));
          const tier = getIntensityTier(pct);
          const label = escapeHtml(slot.label || "");
          const topic = escapeHtml(slot.topic || "Actividad de la reunión");
          return `
            <div class="thermal-slot" role="listitem" tabindex="0" aria-label="${label}: ${pct}% — ${topic}">
              <div class="thermal-tooltip"><strong>${label} · ${pct}%</strong><br />${topic}</div>
              <div class="thermal-col-track">
                <div class="thermal-col-bar tier-${tier}" style="height: ${pct}%;"></div>
              </div>
              <span class="thermal-slot-label">${label}</span>
            </div>`;
        })
        .join("");
    } else {
      els.heatmapTimelineSection.classList.add("hidden");
      els.heatmapTimeline.innerHTML = "";
    }

    topics.sort((a, b) => (Number(b.intensity) || 0) - (Number(a.intensity) || 0));
    els.heatmapTopicsCount.textContent = `${topics.length} ${topics.length === 1 ? "tema" : "temas"}`;

    els.heatmapTopics.innerHTML = topics
      .map((topic) => {
        const pct = Math.max(0, Math.min(100, Math.round(Number(topic.intensity) || 0)));
        const tier = getIntensityTier(pct);
        const catKey = String(topic.category || "context").toLowerCase();
        const catLabel = HEAT_CATEGORY_LABELS[catKey] || "Contexto";
        const speakers = Array.isArray(topic.speakers) ? topic.speakers.filter(Boolean) : [];
        const adrIds = Array.isArray(topic.adr_ids) ? topic.adr_ids.filter(Boolean) : [];
        const quotes = Number(topic.important_quotes) || 0;
        const timeSlot = topic.time_slot ? `<span class="heat-time-slot">${escapeHtml(topic.time_slot)}</span>` : "";

        const metaParts = [];
        if (speakers.length > 0) {
          metaParts.push(`<span class="heat-meta-speakers">${escapeHtml(speakers.join(" · "))}</span>`);
        }
        if (quotes > 0) {
          metaParts.push(
            `<span class="heat-meta-stars"><svg class="icon" viewBox="0 0 24 24" aria-hidden="true"><polygon points="12 2.5 15.09 8.76 22 9.77 17 14.64 18.18 21.52 12 18.27 5.82 21.52 7 14.64 2 9.77 8.91 8.76 12 2.5" /></svg>${quotes} ${quotes === 1 ? "destacada" : "destacadas"}</span>`
          );
        }
        if (adrIds.length > 0) {
          const chips = adrIds
            .map((id) => `<button type="button" class="adr-cite" data-adr-id="${escapeHtml(id)}">${escapeHtml(id)}</button>`)
            .join("");
          metaParts.push(`<span class="heat-meta-adrs">${chips}</span>`);
        }

        return `
          <article class="heat-topic-row">
            <div class="heat-topic-top">
              <div class="heat-topic-title-wrap">
                <h4 class="heat-topic-title">${escapeHtml(topic.title || "Tema")}</h4>
                <span class="heat-cat tier-${tier}">${escapeHtml(catLabel)}</span>
                ${timeSlot}
              </div>
              <span class="heat-score tier-${tier}">${pct}%</span>
            </div>
            <div class="heat-bar-track" aria-hidden="true">
              <div class="heat-bar-fill tier-${tier}" style="width: ${pct}%;"></div>
            </div>
            ${topic.summary ? `<p class="heat-topic-summary">${renderInlineMarkdown(topic.summary)}</p>` : ""}
            ${metaParts.length ? `<div class="heat-topic-meta">${metaParts.join("")}</div>` : ""}
          </article>`;
      })
      .join("");
  }

  function updateNotesPanels(meeting) {
    currentSummaryMarkdown = meeting?.rolling_summary || "";
    currentMinutesMarkdown = meeting?.final_minutes || "";
    currentUserNotes = meeting?.user_notes || "";

    if (document.activeElement !== els.userNotesEditor && !userNotesTimer) {
      els.userNotesEditor.value = currentUserNotes;
      autoResizeTextarea(els.userNotesEditor);
      els.userNotesStatus.textContent = "";
      els.userNotesStatus.classList.remove("is-saved");
    }

    if (currentSummaryMarkdown) {
      els.rollingSummaryBody.classList.remove("muted-copy");
      els.rollingSummaryBody.innerHTML = renderRichText(currentSummaryMarkdown);
    } else {
      els.rollingSummaryBody.classList.add("muted-copy");
      els.rollingSummaryBody.textContent = "Todavía no se ha generado un resumen.";
    }

    if (!state.editingMinutes) {
      updateMinutesPreviewDom();
    } else if (document.activeElement !== els.finalMinutesEditor && !minutesSaveTimer) {
      els.finalMinutesEditor.value = currentMinutesMarkdown;
    }

    renderHeatmap(parseHeatmapJson(meeting?.heatmap_json));
    syncLiveEmptyState();
    syncActionButtonsState();
  }

  async function ensureDraftMeetingExists() {
    if (state.viewingMeetingId) return state.viewingMeetingId;
    if (creatingDraftPromise) return creatingDraftPromise;

    creatingDraftPromise = (async () => {
      const title =
        getMeetingTitle() ||
        `Reunión ${new Date().toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" })}`;
      const res = await fetch("/api/meetings", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          title,
          role: state.role,
          language: state.language,
        }),
      });
      if (!res.ok) return null;
      const data = await res.json();
      if (data.meeting?.id) {
        state.viewingMeetingId = data.meeting.id;
        syncMeetingQueryParam(data.meeting.id);
        await refreshMeetingsList();
        return data.meeting.id;
      }
      return null;
    })();

    try {
      return await creatingDraftPromise;
    } finally {
      creatingDraftPromise = null;
    }
  }

  async function saveUserNotesNow() {
    const text = els.userNotesEditor.value;
    if (!state.viewingMeetingId && !text.trim()) {
      els.userNotesStatus.textContent = "";
      return;
    }

    const meetingId = await ensureDraftMeetingExists();
    if (!meetingId) return;

    els.userNotesStatus.textContent = "Guardando...";
    els.userNotesStatus.classList.remove("is-saved");

    try {
      const res = await fetch(`/api/meetings/${encodeURIComponent(meetingId)}`, {
        method: "PATCH",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ user_notes: text }),
      });
      if (res.ok) {
        currentUserNotes = text;
        els.userNotesStatus.textContent = "Guardado";
        els.userNotesStatus.classList.add("is-saved");
      } else {
        els.userNotesStatus.textContent = "Error al guardar";
      }
    } catch {
      els.userNotesStatus.textContent = "Error al guardar";
    }
  }

  function scheduleUserNotesSave() {
    autoResizeTextarea(els.userNotesEditor);
    syncLiveEmptyState();
    els.userNotesStatus.textContent = "Editando...";
    els.userNotesStatus.classList.remove("is-saved");
    if (userNotesTimer) clearTimeout(userNotesTimer);
    userNotesTimer = setTimeout(() => {
      userNotesTimer = null;
      saveUserNotesNow();
    }, 600);
  }

  async function saveFinalMinutesNow() {
    const text = els.finalMinutesEditor.value;
    const meetingId = await ensureDraftMeetingExists();
    if (!meetingId) return;

    els.minutesSaveStatus.textContent = "Guardando...";
    els.minutesSaveStatus.classList.remove("is-saved");
    try {
      const res = await fetch(`/api/meetings/${encodeURIComponent(meetingId)}`, {
        method: "PATCH",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ final_minutes: text }),
      });
      if (res.ok) {
        currentMinutesMarkdown = text;
        updateMinutesPreviewDom();
        syncActionButtonsState();
        els.minutesSaveStatus.textContent = "Guardado";
        els.minutesSaveStatus.classList.add("is-saved");
      } else {
        els.minutesSaveStatus.textContent = "Error al guardar";
      }
    } catch {
      els.minutesSaveStatus.textContent = "Error al guardar";
    }
  }

  function scheduleMinutesSave() {
    els.minutesSaveStatus.textContent = "Editando...";
    els.minutesSaveStatus.classList.remove("is-saved");
    if (minutesSaveTimer) clearTimeout(minutesSaveTimer);
    minutesSaveTimer = setTimeout(() => {
      minutesSaveTimer = null;
      saveFinalMinutesNow();
    }, 650);
  }

  /* === Floating Selection Contextual AI Popover === */
  function hideSelectionPopover() {
    els.selectionPopover.classList.add("hidden");
  }

  function positionSelectionPopover(x, y) {
    els.selectionPopover.classList.remove("hidden");
    const popRect = els.selectionPopover.getBoundingClientRect();
    const pad = 10;
    let left = x - popRect.width / 2;
    left = Math.max(pad, Math.min(window.innerWidth - popRect.width - pad, left));
    let top = y - popRect.height - 10;
    if (top < pad) {
      top = Math.min(window.innerHeight - popRect.height - pad, y + 18);
    }
    els.selectionPopover.style.left = `${Math.round(left)}px`;
    els.selectionPopover.style.top = `${Math.round(top)}px`;
  }

  function getActiveSelectionContext() {
    if (document.activeElement === els.userNotesEditor) {
      const start = els.userNotesEditor.selectionStart;
      const end = els.userNotesEditor.selectionEnd;
      if (typeof start === "number" && typeof end === "number" && end > start) {
        return els.userNotesEditor.value.slice(start, end).trim();
      }
    }
    const sel = window.getSelection();
    if (sel && !sel.isCollapsed) {
      const text = sel.toString().trim();
      if (text) return text;
    }
    return "";
  }

  function inspectSelectionForPopover(mouseEvt = null) {
    // Case 1: Selection inside #user-notes-editor textarea
    if (document.activeElement === els.userNotesEditor) {
      const start = els.userNotesEditor.selectionStart;
      const end = els.userNotesEditor.selectionEnd;
      if (typeof start === "number" && typeof end === "number" && end > start) {
        const selected = els.userNotesEditor.value.slice(start, end).trim();
        if (selected.length >= 2) {
          state.selectedContextText = selected;
          const rect = els.userNotesEditor.getBoundingClientRect();
          const x = mouseEvt && mouseEvt.clientX ? mouseEvt.clientX : rect.left + Math.min(rect.width * 0.5, 220);
          const y = mouseEvt && mouseEvt.clientY ? mouseEvt.clientY : rect.top + 28;
          positionSelectionPopover(x, y);
          return;
        }
      }
    }

    // Case 2: DOM selection inside #transcript-list (or #rolling-summary-body)
    const sel = window.getSelection();
    if (sel && !sel.isCollapsed && sel.rangeCount > 0) {
      const text = sel.toString().trim();
      if (text.length >= 2) {
        const range = sel.getRangeAt(0);
        const container = range.commonAncestorContainer;
        const hostEl = container.nodeType === 1 ? container : container.parentElement;
        if (hostEl && hostEl.closest("#transcript-list, #rolling-summary-body")) {
          const rect = range.getBoundingClientRect();
          if (rect.width > 0 || rect.height > 0) {
            state.selectedContextText = text;
            positionSelectionPopover(rect.left + rect.width / 2, rect.top);
            return;
          }
        }
      }
    }

    hideSelectionPopover();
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

  async function openFullTranscriptModal() {
    if (!state.viewingMeetingId) return;
    els.btnFullTranscript.disabled = true;
    try {
      const res = await fetch(`/api/meetings/${encodeURIComponent(state.viewingMeetingId)}/transcript`);
      if (!res.ok) {
        showAlert("No se pudo cargar la transcripción completa.");
        return;
      }
      const data = await res.json();
      state.fullTranscriptMarkdown = data.markdown || "";
      state.fullTranscriptTitle = data.title || getMeetingTitle() || "transcripcion";

      els.transcriptModalTitle.textContent = `Transcripción · ${state.fullTranscriptTitle}`;
      const speakersStr = Array.isArray(data.speakers) && data.speakers.length
        ? `Hablantes: ${data.speakers.join(", ")}`
        : "Sin hablantes";
      els.transcriptModalMeta.textContent = `${data.segment_count ?? 0} intervenciones · ${data.important_count ?? 0} importantes · ${speakersStr}`;
      els.transcriptModalContent.innerHTML = state.fullTranscriptMarkdown
        ? renderRichText(state.fullTranscriptMarkdown)
        : '<p class="muted-copy">Todavía no hay transcripción registrada en esta reunión.</p>';
      els.transcriptDialog.showModal();
    } catch (err) {
      showAlert(`Error cargando transcripción: ${err}`);
    } finally {
      els.btnFullTranscript.disabled = !state.viewingMeetingId;
    }
  }

  function downloadMarkdownFile(filename, content) {
    const slug = String(filename || "transcripcion")
      .toLowerCase()
      .replace(/[^a-z0-9áéíóúñ_-]+/gi, "-")
      .replace(/^-+|-+$/g, "") || "transcripcion";
    const blob = new Blob([content || ""], { type: "text/markdown;charset=utf-8" });
    const url = URL.createObjectURL(blob);
    const a = document.createElement("a");
    a.href = url;
    a.download = `${slug}-transcripcion.md`;
    document.body.appendChild(a);
    a.click();
    a.remove();
    URL.revokeObjectURL(url);
  }

  async function generateHeatmap() {
    if (!state.viewingMeetingId) {
      showAlert("Inicia o selecciona una reunión primero.");
      return;
    }
    els.btnGenerateHeatmap.disabled = true;
    els.btnGenerateHeatmap.textContent = "Generando...";
    try {
      const res = await fetch(`/api/meetings/${encodeURIComponent(state.viewingMeetingId)}/heatmap`, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
      });
      if (!res.ok) {
        showAlert("No se pudo generar el mapa de calor.");
        return;
      }
      const data = await res.json();
      if (data.heatmap) {
        renderHeatmap(data.heatmap);
      }
    } catch (err) {
      showAlert(`Error generando mapa de calor: ${err}`);
    } finally {
      els.btnGenerateHeatmap.disabled = false;
      els.btnGenerateHeatmap.textContent = state.currentHeatmap ? "Actualizar mapa" : "Generar mapa de calor";
    }
  }

  async function toggleSegmentImportant(segId) {
    const seg = state.segments.find((s) => String(s.id) === String(segId));
    if (!seg) return;
    const nextVal = !Boolean(seg.is_important);
    seg.is_important = nextVal;
    renderTranscript(false, true);

    try {
      const res = await fetch(`/api/segments/${encodeURIComponent(segId)}`, {
        method: "PATCH",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ is_important: nextVal }),
      });
      if (res.ok) {
        const data = await res.json();
        if (data.segment) {
          const idx = state.segments.findIndex((s) => String(s.id) === String(data.segment.id));
          if (idx >= 0) state.segments[idx] = data.segment;
          renderTranscript(false, true);
        }
      }
    } catch (err) {
      showAlert(`No se pudo actualizar el destacado: ${err}`);
    }
  }

  async function applySpeakerRename(segId, oldSpeaker, newSpeaker, scope) {
    const cleaned = (newSpeaker || "").trim();
    state.editingSpeakerSegId = null;
    if (!cleaned || cleaned === oldSpeaker) {
      renderTranscript(false, true);
      return;
    }

    try {
      if (scope === "all" && state.viewingMeetingId) {
        const res = await fetch(
          `/api/meetings/${encodeURIComponent(state.viewingMeetingId)}/rename-speaker`,
          {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ old_speaker: oldSpeaker, new_speaker: cleaned }),
          }
        );
        if (res.ok) {
          const data = await res.json();
          if (Array.isArray(data.segments)) {
            state.segments = data.segments;
            markHistorySeen();
          }
          showInspectorStatus(`Renombrado «${oldSpeaker}» a «${cleaned}» (${data.updated_count ?? 0}).`);
        }
      } else {
        const res = await fetch(`/api/segments/${encodeURIComponent(segId)}`, {
          method: "PATCH",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ speaker: cleaned }),
        });
        if (res.ok) {
          const data = await res.json();
          if (data.segment) {
            const idx = state.segments.findIndex((s) => String(s.id) === String(data.segment.id));
            if (idx >= 0) state.segments[idx] = data.segment;
          }
        }
      }
    } catch (err) {
      showAlert(`Error renombrando hablante: ${err}`);
    } finally {
      renderTranscript(false, true);
    }
  }

  async function identifySpeakers() {
    if (!state.viewingMeetingId) return;
    els.btnIdentifySpeakers.disabled = true;
    els.identifySpeakersLabel.textContent = "Identificando...";
    try {
      const res = await fetch(
        `/api/meetings/${encodeURIComponent(state.viewingMeetingId)}/identify-speakers`,
        { method: "POST" }
      );
      if (!res.ok) {
        showInspectorStatus("No se pudieron identificar hablantes.");
        return;
      }
      const data = await res.json();
      if (Array.isArray(data.segments)) {
        state.segments = data.segments;
        markHistorySeen();
        renderTranscript(false, true);
      }
      if (data.note) {
        showInspectorStatus(data.note);
      } else {
        showInspectorStatus(
          data.updated_count > 0
            ? `${data.updated_count} intervenciones actualizadas con nombre de hablante.`
            : "No se detectaron nuevos nombres de hablantes con suficiente confianza."
        );
      }
    } catch (err) {
      showInspectorStatus(`Error: ${err}`);
    } finally {
      els.identifySpeakersLabel.textContent = "Identificar hablantes";
      syncActionButtonsState();
    }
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
    if (userNotesTimer) {
      clearTimeout(userNotesTimer);
      userNotesTimer = null;
    }
    if (minutesSaveTimer) {
      clearTimeout(minutesSaveTimer);
      minutesSaveTimer = null;
    }
    const res = await fetch(`/api/meetings/${encodeURIComponent(meetingId)}`);
    if (!res.ok) return;
    const data = await res.json();
    state.viewingMeetingId = data.meeting.id;
    state.unreadByMeeting[data.meeting.id] = 0;
    state.editingSpeakerSegId = null;
    setMinutesEditMode(false);
    els.minutesSaveStatus.textContent = "";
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
    const targetMeetingId = state.viewingMeetingId || (await ensureDraftMeetingExists());
    if (!targetMeetingId) {
      showAlert("Inicia o selecciona una reunión primero.");
      return;
    }
    if (state.streamingMeetings.has(targetMeetingId)) return;

    const isSummary = action === "rolling_summary";
    const isMinutes = action === "final_minutes";
    const isDocumentAction = isSummary || isMinutes;

    if (isMinutes) {
      setMinutesEditMode(false);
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
        els.rollingSummaryBody.innerHTML = '<p class="muted-copy">Actualizando resumen de la reunión...</p>';
      } else if (isMinutes) {
        els.finalMinutesBody.classList.remove("muted-copy");
        els.finalMinutesBody.innerHTML = '<p class="muted-copy">Generando borrador del acta...</p>';
      } else {
        els.copilotSection.classList.remove("hidden");
        els.canvasEmpty.classList.add("hidden");
        els.activeResponseSlot.innerHTML = buildEntryHtml(action, "", Date.now() / 1000, true, true, userNote);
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
                els.finalMinutesEditor.value = accumulated;
                els.btnCopyMinutes.classList.remove("hidden");
              } else {
                const bodyEl = activeBodyEl();
                if (bodyEl) {
                  bodyEl.innerHTML = renderRichText(accumulated);
                } else {
                  els.activeResponseSlot.innerHTML = buildEntryHtml(action, accumulated, Date.now() / 1000, true, false, userNote);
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

  function triggerQuickContext(explicitText = "") {
    const selected = explicitText || getActiveSelectionContext() || els.customAskInput.value.trim();
    if (selected) {
      if (selected === els.customAskInput.value.trim()) {
        els.customAskInput.value = "";
      }
      runCopilotAction("explain_context", selected);
      return;
    }
    const latestSeg = state.segments.length ? state.segments[state.segments.length - 1].text : "";
    const fallbackNote =
      latestSeg ||
      (els.userNotesEditor.value || "").trim().slice(-240) ||
      "Explica el contexto clave del punto actual de la reunión";
    runCopilotAction("explain_context", fallbackNote);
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
          syncLiveEmptyState();
        } else if (msgMid) {
          state.unreadByMeeting[msgMid] = (state.unreadByMeeting[msgMid] || 0) + 1;
          renderMeetings();
        }
        syncSessionControls();
      } else if (msg.type === "segment_updated" && msg.segment) {
        if (msgMid === state.viewingMeetingId) {
          const idx = state.segments.findIndex((s) => String(s.id) === String(msg.segment.id));
          if (idx >= 0) state.segments[idx] = msg.segment;
          else state.segments.push(msg.segment);
          renderTranscript(false, true);
        }
      } else if (msg.type === "segments_replaced" && Array.isArray(msg.segments)) {
        if (msgMid === state.viewingMeetingId) {
          state.segments = msg.segments;
          markHistorySeen();
          renderTranscript(false, true);
        }
      } else if (msg.type === "meeting_updated" && msg.meeting) {
        const idx = state.meetings.findIndex((m) => m.id === msg.meeting.id);
        if (idx >= 0) {
          state.meetings[idx] = { ...state.meetings[idx], ...msg.meeting };
          renderMeetings();
        }
        if (msgMid === state.viewingMeetingId) {
          if (document.activeElement !== els.meetingTitleInput && msg.meeting.title) {
            setMeetingTitle(msg.meeting.title);
          }
          updateNotesPanels(msg.meeting);
        }
      } else if (msg.type === "insight" && msg.insight) {
        if (msgMid === state.viewingMeetingId) {
          if (msg.insight.kind === "final_minutes") {
            currentMinutesMarkdown = msg.insight.content;
            if (!state.editingMinutes) {
              updateMinutesPreviewDom();
            }
            els.finalMinutesEditor.value = msg.insight.content;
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

  els.userNotesEditor.addEventListener("input", scheduleUserNotesSave);
  els.userNotesEditor.addEventListener("blur", () => {
    if (userNotesTimer) {
      clearTimeout(userNotesTimer);
      userNotesTimer = null;
      saveUserNotesNow();
    }
  });

  els.userNotesEditor.addEventListener("mouseup", (e) => setTimeout(() => inspectSelectionForPopover(e), 0));
  els.userNotesEditor.addEventListener("keyup", () => inspectSelectionForPopover(null));
  els.transcriptList.addEventListener("mouseup", (e) => setTimeout(() => inspectSelectionForPopover(e), 0));

  document.addEventListener("selectionchange", () => {
    if (document.activeElement === els.userNotesEditor) return;
    const sel = window.getSelection();
    if (!sel || sel.isCollapsed) {
      hideSelectionPopover();
    }
  });

  els.btnSelectionContext.addEventListener("mousedown", (e) => {
    e.preventDefault();
  });

  els.btnSelectionContext.addEventListener("click", () => {
    const picked = state.selectedContextText || getActiveSelectionContext();
    hideSelectionPopover();
    if (picked) {
      runCopilotAction("explain_context", picked);
    }
  });

  // Preserve highlighted text when clicking the bottom "Contexto IA" quick button
  let pendingQuickSelection = "";
  els.btnQuickContext.addEventListener("mousedown", () => {
    pendingQuickSelection = getActiveSelectionContext();
  });
  els.btnQuickContext.addEventListener("click", () => {
    const picked = pendingQuickSelection || getActiveSelectionContext();
    pendingQuickSelection = "";
    hideSelectionPopover();
    triggerQuickContext(picked);
  });

  els.btnToggleMinutesEdit.addEventListener("click", async () => {
    if (state.editingMinutes) {
      if (minutesSaveTimer) {
        clearTimeout(minutesSaveTimer);
        minutesSaveTimer = null;
      }
      await saveFinalMinutesNow();
      setMinutesEditMode(false);
    } else {
      setMinutesEditMode(true);
    }
  });

  els.finalMinutesEditor.addEventListener("input", scheduleMinutesSave);
  els.finalMinutesEditor.addEventListener("blur", () => {
    if (minutesSaveTimer) {
      clearTimeout(minutesSaveTimer);
      minutesSaveTimer = null;
      saveFinalMinutesNow();
    }
  });

  els.btnFullTranscript.addEventListener("click", openFullTranscriptModal);
  els.btnCloseTranscriptModal.addEventListener("click", () => els.transcriptDialog.close());
  els.btnCopyFullTranscript.addEventListener("click", async () => {
    if (!state.fullTranscriptMarkdown) return;
    await navigator.clipboard.writeText(state.fullTranscriptMarkdown);
    els.btnCopyFullTranscript.textContent = "Copiado";
    setTimeout(() => (els.btnCopyFullTranscript.textContent = "Copiar"), 1400);
  });
  els.btnDownloadFullTranscript.addEventListener("click", () => {
    downloadMarkdownFile(state.fullTranscriptTitle, state.fullTranscriptMarkdown);
  });

  els.btnGenerateHeatmap.addEventListener("click", generateHeatmap);

  els.btnFilterImportant.addEventListener("click", () => {
    state.onlyImportant = !state.onlyImportant;
    renderTranscript(false, false);
  });

  els.btnIdentifySpeakers.addEventListener("click", identifySpeakers);

  els.btnNewMeeting.addEventListener("click", async () => {
    if (
      state.viewingMeetingId &&
      state.viewingMeetingId !== state.recordingMeetingId &&
      state.segments.length === 0 &&
      state.insights.length === 0 &&
      !(els.userNotesEditor.value || "").trim()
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
  els.transcriptSearch.addEventListener("input", () => renderTranscript(false, false));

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

  // Inline speaker rename submit inside transcript list
  els.transcriptList.addEventListener("submit", async (e) => {
    const form = e.target.closest(".speaker-rename-form");
    if (!form) return;
    e.preventDefault();
    const segId = form.dataset.renameSegId;
    const oldSpeaker = form.dataset.oldSpeaker;
    const input = form.querySelector(".speaker-rename-input");
    await applySpeakerRename(segId, oldSpeaker, input?.value, "all");
  });

  els.transcriptList.addEventListener("keydown", (e) => {
    if (e.key === "Escape" && state.editingSpeakerSegId !== null) {
      state.editingSpeakerSegId = null;
      renderTranscript(false, true);
    }
  });

  document.addEventListener("scroll", hideSelectionPopover, true);

  document.addEventListener("mousedown", (e) => {
    if (!e.target.closest("#selection-popover")) {
      if (!e.target.closest("#user-notes-editor") && !e.target.closest("#transcript-list")) {
        hideSelectionPopover();
      }
    }
  });

  document.addEventListener("click", async (e) => {
    const renameCancel = e.target.closest("[data-rename-cancel]");
    if (renameCancel) {
      state.editingSpeakerSegId = null;
      renderTranscript(false, true);
      return;
    }

    const renameSingle = e.target.closest("[data-rename-scope='single']");
    if (renameSingle) {
      const form = renameSingle.closest(".speaker-rename-form");
      if (form) {
        const input = form.querySelector(".speaker-rename-input");
        await applySpeakerRename(form.dataset.renameSegId, form.dataset.oldSpeaker, input?.value, "single");
      }
      return;
    }

    const editSpeakerBtn = e.target.closest("[data-edit-speaker-id]");
    if (editSpeakerBtn) {
      const segId = editSpeakerBtn.dataset.editSpeakerId;
      state.editingSpeakerSegId =
        String(state.editingSpeakerSegId) === String(segId) ? null : segId;
      renderTranscript(false, true);
      return;
    }

    const starBtn = e.target.closest("[data-seg-star-id]");
    if (starBtn) {
      await toggleSegmentImportant(starBtn.dataset.segStarId);
      return;
    }

    const segCtxBtn = e.target.closest("[data-seg-context-id]");
    if (segCtxBtn) {
      const seg = state.segments.find((s) => String(s.id) === String(segCtxBtn.dataset.segContextId));
      if (seg?.text) {
        runCopilotAction("explain_context", seg.text);
      }
      return;
    }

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
      desc: "Documentos Markdown cargados en modo Participant para añadir contexto y contrastar propuestas.",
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

  // Support ?inspector=1, ?view=live|notes|heatmap, and ?settings=audio|stt|llm|adrs query params
  if (params.get("inspector") === "1") {
    setInspectorOpen(true);
  }
  const initialView = params.get("view") || params.get("tab");
  if (initialView === "live" || initialView === "notes" || initialView === "heatmap") {
    setView(initialView);
  }

  window.addEventListener("keydown", (e) => {
    if (e.key === "Escape") {
      hideSelectionPopover();
      return;
    }
    const map = {
      F1: "explain_context",
      F2: "draft_message",
      F3: "rolling_summary",
      F5: "final_minutes",
    };
    const action = map[e.key];
    if (!action) return;
    e.preventDefault();
    if (action === "explain_context") {
      triggerQuickContext();
    } else {
      runCopilotAction(action);
    }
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
