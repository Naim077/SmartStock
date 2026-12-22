(function () {
  const $ = window.jQuery;
  const root = $('#ai-assistant-root').get(0);
  if (!root) return;

  const SIDEBAR_PREF_KEY = "smartstock.ai.sidebarOpen";
  const LAST_SESSION_KEY = "smartstock.ai.lastSessionId";

  const askUrl = $(root).attr('data-ask-url');
  const sessionUrlTemplate = $(root).attr('data-session-url-template');
  const deleteSessionUrlTemplate = $(root).attr('data-delete-session-url-template');
  const initialActiveSessionId = ($(root).attr('data-active-session-id') || "").trim();
  const isReady = $(root).attr('data-is-ready') === "true";

  const form = $('#ai-chat-form').get(0);
  const input = $('#ai-question-input').get(0);
  const sendBtn = $('#ai-send-btn').get(0);
  const newChatBtn = $('#ai-new-chat-btn').get(0);
  const newChatSideBtn = $('#ai-new-chat-side-btn').get(0);
  const sidebarToggleBtn = $('#ai-sidebar-toggle').get(0);
  const sidebarCloseBtn = $('#ai-sidebar-close-btn').get(0);
  const sidebarBackdrop = $('#ai-sidebar-backdrop').get(0);
  const searchInput = $('#ai-history-search-input').get(0);
  const sessionListEl = $('#ai-session-list').get(0);
  const activeTitleEl = $('#ai-active-title').get(0);
  const activeSubtitleEl = $('#ai-active-subtitle').get(0);
  const messagesEl = $('#ai-chat-messages').get(0);
  const welcomeEl = $('#ai-welcome').get(0);
  const errorEl = $('#ai-inline-error').get(0);

  let sessions = [];
  try {
    const seedEl = $('#ai-sessions-seed').get(0);
    sessions = seedEl ? JSON.parse(seedEl.textContent || "[]") : [];
  } catch {
    sessions = [];
  }

  let activeSessionId = null;
  let conversationHistory = [];
  let isBusy = false;

  function safeStorageGet(key) {
    try { return window.localStorage.getItem(key); } catch { return null; }
  }

  function safeStorageSet(key, value) {
    try {
      if (value === null || value === undefined || value === "") {
        window.localStorage.removeItem(key);
      } else {
        window.localStorage.setItem(key, value);
      }
    } catch { }
  }

  function getAntiForgeryToken() {
    const tokenInput = $(form).find('input[name="__RequestVerificationToken"]').get(0);
    return tokenInput ? tokenInput.value : "";
  }

  function escapeHtml(text) {
    return String(text ?? "")
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;")
      .replace(/'/g, "&#39;");
  }

  function formatInline(escapedLine) {
    return escapedLine
      .replace(/`([^`]+)`/g, "<code>$1</code>")
      .replace(/\*\*([^*]+)\*\*/g, "<strong>$1</strong>")
      .replace(/\*([^*\n]+)\*/g, "<em>$1</em>");
  }

  // Strictly escapes all raw HTML before rendering a safe subset of Markdown.
  function renderSafeMarkdown(rawText) {
    const text = String(rawText ?? "").replace(/\r\n/g, "\n").trim();
    if (!text) return "<p></p>";

    const lines = text.split("\n");
    const htmlParts = [];
    let i = 0;

    while (i < lines.length) {
      const trimmed = lines[i].trim();
      if (!trimmed) { i++; continue; }

      const headingMatch = trimmed.match(/^(#{1,4})\s+(.+)$/);
      if (headingMatch) {
        const tag = headingMatch[1].length <= 2 ? "h3" : "h4";
        htmlParts.push(`<${tag}>${formatInline(escapeHtml(headingMatch[2]))}</${tag}>`);
        i++;
        continue;
      }

      if (trimmed.includes("|") && i + 1 < lines.length && /^\|?[\s:\-|]+\|[\s:\-|]*$/.test(lines[i + 1].trim())) {
        const headerCells = splitTableRow(trimmed);
        i += 2;
        const bodyRows = [];
        while (i < lines.length && lines[i].trim().includes("|") && lines[i].trim().length > 0) {
          bodyRows.push(splitTableRow(lines[i].trim()));
          i++;
        }
        const thead = `<thead><tr>${headerCells.map((c) => `<th>${formatInline(escapeHtml(c))}</th>`).join("")}</tr></thead>`;
        const tbody = `<tbody>${bodyRows.map((r) => `<tr>${r.map((c) => `<td>${formatInline(escapeHtml(c))}</td>`).join("")}</tr>`).join("")}</tbody>`;
        htmlParts.push(`<div class="ai-md-table-wrap"><table>${thead}${tbody}</table></div>`);
        continue;
      }

      if (/^[-*•]\s+/.test(trimmed)) {
        const items = [];
        while (i < lines.length && /^[-*•]\s+/.test(lines[i].trim())) {
          items.push(formatInline(escapeHtml(lines[i].trim().replace(/^[-*•]\s+/, ""))));
          i++;
        }
        htmlParts.push(`<ul>${items.map((it) => `<li>${it}</li>`).join("")}</ul>`);
        continue;
      }

      if (/^\d+\.\s+/.test(trimmed)) {
        const items = [];
        while (i < lines.length && /^\d+\.\s+/.test(lines[i].trim())) {
          items.push(formatInline(escapeHtml(lines[i].trim().replace(/^\d+\.\s+/, ""))));
          i++;
        }
        htmlParts.push(`<ol>${items.map((it) => `<li>${it}</li>`).join("")}</ol>`);
        continue;
      }

      const paraLines = [];
      while (i < lines.length) {
        const curr = lines[i].trim();
        if (!curr || /^(#{1,4})\s+/.test(curr) || /^[-*•]\s+/.test(curr) || /^\d+\.\s+/.test(curr)) break;
        if (curr.includes("|") && i + 1 < lines.length && /^\|?[\s:\-|]+\|[\s:\-|]*$/.test(lines[i + 1].trim())) break;
        paraLines.push(formatInline(escapeHtml(lines[i])));
        i++;
      }
      htmlParts.push(`<p>${paraLines.join("<br>")}</p>`);
    }

    return htmlParts.join("");
  }

  function splitTableRow(row) {
    let cleaned = row.trim();
    if (cleaned.startsWith("|")) cleaned = cleaned.slice(1);
    if (cleaned.endsWith("|")) cleaned = cleaned.slice(0, -1);
    return cleaned.split("|").map((cell) => cell.trim());
  }

  function isMobileViewport() {
    return window.matchMedia("(max-width: 900px)").matches;
  }

  function setSidebarOpen(open, persist = true) {
    $(root).toggleClass("is-sidebar-collapsed", !open);
    $(sidebarToggleBtn).attr("aria-expanded", open ? "true" : "false");
    if (persist && !isMobileViewport()) {
      safeStorageSet(SIDEBAR_PREF_KEY, open ? "true" : "false");
    }
  }

  function updateUrlForSession(sessionId) {
    const url = new URL(window.location.href);
    if (sessionId) {
      url.searchParams.set("session", sessionId);
      url.searchParams.delete("new");
      safeStorageSet(LAST_SESSION_KEY, sessionId);
    } else {
      url.searchParams.delete("session");
      safeStorageSet(LAST_SESSION_KEY, "");
    }
    window.history.replaceState(null, "", url.pathname + (url.search || ""));
  }

  function getDateGroupLabel(dateIso) {
    const dt = new Date(dateIso);
    const now = new Date();
    const startOfToday = new Date(now.getFullYear(), now.getMonth(), now.getDate()).getTime();
    const startOfDate = new Date(dt.getFullYear(), dt.getMonth(), dt.getDate()).getTime();
    const diffDays = Math.floor((startOfToday - startOfDate) / 86400000);
    if (diffDays <= 0) return "Today";
    if (diffDays === 1) return "Yesterday";
    if (diffDays <= 7) return "Previous 7 days";
    return "Older";
  }

  function renderSessionList() {
    if (!sessionListEl) return;
    const filter = (searchInput?.value || "").trim().toLowerCase();

    const filtered = sessions
      .slice()
      .sort((a, b) => new Date(b.lastUpdatedUtc) - new Date(a.lastUpdatedUtc))
      .filter((s) => !filter || (s.title || "").toLowerCase().includes(filter));

    if (filtered.length === 0) {
      $(sessionListEl).html(`<div class="ai-history-empty">${filter ? "No matching conversations." : "Your saved conversations will appear here."}</div>`);
      return;
    }

    const groups = new Map();
    filtered.forEach((s) => {
      const label = getDateGroupLabel(s.lastUpdatedUtc);
      if (!groups.has(label)) groups.set(label, []);
      groups.get(label).push(s);
    });

    const parts = [];
    groups.forEach((items, label) => {
      parts.push(`<div class="ai-session-group-label">${escapeHtml(label)}</div>`);
      items.forEach((s) => {
        const isActive = activeSessionId && s.sessionId.toLowerCase() === activeSessionId.toLowerCase();
        const turnsLabel = s.turnCount === 1 ? "1 message" : `${s.turnCount} messages`;
        const actionHtml = s.anyLegalHold
          ? `<span class="ai-session-lock" title="Legal hold"><svg class="icon" aria-hidden="true"><use href="#i-lock"></use></svg></span>`
          : `<button type="button" class="ai-session-delete" data-delete-session="${escapeHtml(s.sessionId)}" aria-label="Delete conversation" title="Delete conversation"><svg class="icon" aria-hidden="true"><use href="#i-trash"></use></svg></button>`;

        parts.push(`
          <div class="ai-session-item${isActive ? " is-active" : ""}" data-session-row="${escapeHtml(s.sessionId)}">
            <button type="button" class="ai-session-open" data-open-session="${escapeHtml(s.sessionId)}" title="${escapeHtml(s.title)}">
              <svg class="icon" aria-hidden="true"><use href="#i-message"></use></svg>
              <span class="ai-session-copy">
                <span class="ai-session-title">${escapeHtml(s.title || "New conversation")}</span>
                <span class="ai-session-meta">${escapeHtml(turnsLabel)}</span>
              </span>
            </button>
            ${actionHtml}
          </div>`);
      });
    });

    $(sessionListEl).html(parts.join(""));
  }

  function showError(message) {
    if (!errorEl) return;
    if (!message) {
      $(errorEl).prop('hidden', true);
      $(errorEl).text("");
      return;
    }
    $(errorEl).text(message);
    $(errorEl).prop('hidden', false);
  }

  function setBusy(busy) {
    isBusy = busy;
    if (sendBtn) $(sendBtn).prop('disabled', busy || !isReady);
    if (input) $(input).prop('disabled', busy || !isReady);
    $(document).find('.ai-chip').toArray().forEach((chip) => {
      $(chip).prop('disabled', busy || !isReady);
    });
  }

  function scrollToBottom() {
    if (messagesEl) messagesEl.scrollTop = messagesEl.scrollHeight;
  }

  function clearMessages(showWelcomeScreen) {
    $(messagesEl).find('.ai-message, .ai-loading-thread').toArray().forEach((el) => el.remove());
    if (welcomeEl) $(welcomeEl).prop('hidden', !showWelcomeScreen);
  }

  function appendMessage(role, content, options = {}) {
    if (welcomeEl) $(welcomeEl).prop('hidden', true);

    const wrapper = $('<div>').get(0);
    wrapper.className = `ai-message ai-message-${role === "user" ? "user" : "assistant"}${options.isError ? " ai-message-error" : ""}`;

    const label = $('<span>').get(0);
    label.className = "ai-message-label";
    $(label).text(role === "user" ? "You" : "SmartStock AI");
    $(wrapper).append(label);

    const bubble = $('<div>').get(0);
    bubble.className = "ai-bubble";
    if (role === "user" || options.isError) {
      $(bubble).text(content);
    } else {
      $(bubble).html(renderSafeMarkdown(content));
    }
    $(wrapper).append(bubble);

    if (options.meta) {
      const metaRow = $('<div>').get(0);
      metaRow.className = "ai-meta-row";
      const parts = [];
      if (options.meta.provider && options.meta.model) {
        parts.push(`${options.meta.provider} / ${options.meta.model}`);
      }
      if (typeof options.meta.latencyMilliseconds === "number") {
        parts.push(`${options.meta.latencyMilliseconds} ms`);
      }
      const totalTokens = (options.meta.inputTokens || 0) + (options.meta.outputTokens || 0);
      if (totalTokens > 0) {
        parts.push(`${totalTokens.toLocaleString()} tokens`);
      }
      if (parts.length > 0) {
        $(metaRow).text(parts.join(" · "));
        $(wrapper).append(metaRow);
      }
    }

    if (Array.isArray(options.toolCalls) && options.toolCalls.length > 0) {
      const details = $('<details>').get(0);
      details.className = "ai-tools-details";
      const summary = $('<summary>').get(0);
      $(summary).text(`Data sources used (${options.toolCalls.length} tool ${options.toolCalls.length === 1 ? "call" : "calls"})`);
      $(details).append(summary);

      const list = $('<ul>').get(0);
      list.className = "ai-tool-list";
      options.toolCalls.forEach((tc) => {
        const li = $('<li>').get(0);
        li.className = "ai-tool-item";
        li.style.flexDirection = "column";
        li.style.alignItems = "stretch";

        const top = $('<div>').get(0);
        top.style.display = "flex";
        top.style.flexWrap = "wrap";
        top.style.alignItems = "center";
        top.style.gap = "6px";

        const name = $('<span>').get(0);
        name.className = "ai-tool-name";
        $(name).text(`${tc.stepNo}. ${tc.toolName}`);
        $(top).append(name);

        const badge = $('<span>').get(0);
        badge.className = `status ${tc.outcomeCode === "OK" ? "status-success" : "status-neutral"}`;
        $(badge).text(tc.outcomeCode || "OK");
        $(top).append(badge);

        if (tc.wasTruncated) {
          const trunc = $('<span>').get(0);
          trunc.className = "status status-warning";
          $(trunc).text("Truncated");
          $(top).append(trunc);
        }

        if (tc.dataAsOfUtc) {
          const asOf = $('<span>').get(0);
          const dt = new Date(tc.dataAsOfUtc);
          $(asOf).text(`as of ${dt.toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" })}`);
          $(top).append(asOf);
        }

        $(li).append(top);

        if (tc.descriptorJson || tc.parametersRedactedJson) {
          const pre = $('<pre>').get(0);
          pre.className = "ai-json-snippet";
          const snippets = [];
          if (tc.parametersRedactedJson) snippets.push(`Args: ${tc.parametersRedactedJson}`);
          if (tc.descriptorJson) snippets.push(`Result: ${tc.descriptorJson}`);
          $(pre).text(snippets.join("\n"));
          $(li).append(pre);
        }

        $(list).append(li);
      });
      $(details).append(list);
      $(wrapper).append(details);
    }

    $(messagesEl).append(wrapper);
    scrollToBottom();
    return wrapper;
  }

  function appendTypingIndicator() {
    if (welcomeEl) $(welcomeEl).prop('hidden', true);
    const wrapper = $('<div>').get(0);
    wrapper.className = "ai-message ai-message-assistant";
    $(wrapper).html(`<span class="ai-message-label">SmartStock AI</span><div class="ai-bubble"><div class="ai-typing" aria-label="Thinking"><span></span><span></span><span></span></div></div>`);
    $(messagesEl).append(wrapper);
    scrollToBottom();
    return wrapper;
  }

  function upsertSessionSummary(sessionId, title, startedUtc, status) {
    const existing = sessions.find((s) => s.sessionId.toLowerCase() === sessionId.toLowerCase());
    const nowIso = startedUtc || new Date().toISOString();
    if (existing) {
      existing.turnCount = (existing.turnCount || 0) + 1;
      existing.lastUpdatedUtc = nowIso;
      existing.lastStatus = status || existing.lastStatus;
    } else {
      sessions.unshift({
        sessionId,
        title: title || "New conversation",
        startedUtc: nowIso,
        lastUpdatedUtc: nowIso,
        turnCount: 1,
        lastStatus: status || "Completed",
        anyLegalHold: false
      });
    }
    renderSessionList();
  }

  function startNewChat() {
    activeSessionId = null;
    conversationHistory = [];
    showError("");
    if (activeTitleEl) $(activeTitleEl).text("New conversation");
    if (activeSubtitleEl) $(activeSubtitleEl).text("Read-only assistant backed by live SmartStock data");
    clearMessages(true);
    updateUrlForSession(null);
    renderSessionList();
    if (isMobileViewport()) setSidebarOpen(false, false);
    if (input && isReady) {
      input.value = "";
      input.focus();
    }
  }

  async function openSession(sessionId, closeMobileDrawer = true) {
    if (!sessionId || !sessionUrlTemplate) return;
    showError("");
    activeSessionId = sessionId;
    conversationHistory = [];
    renderSessionList();
    clearMessages(false);

    const loading = $('<div>').get(0);
    loading.className = "ai-loading-thread";
    $(loading).text("Loading conversation...");
    $(messagesEl).append(loading);

    if (closeMobileDrawer && isMobileViewport()) {
      setSidebarOpen(false, false);
    }

    try {
      const url = sessionUrlTemplate.replace("__ID__", encodeURIComponent(sessionId));
      const response = await fetch(url, { headers: { "Accept": "application/json" } });
      loading.remove();

      if (!response.ok) {
        if (response.status === 404) {
          sessions = sessions.filter((s) => s.sessionId.toLowerCase() !== sessionId.toLowerCase());
          startNewChat();
          return;
        }
        showError("Could not load this conversation.");
        clearMessages(true);
        return;
      }

      const data = await response.json();
      activeSessionId = data.sessionId;
      updateUrlForSession(data.sessionId);
      if (activeTitleEl) $(activeTitleEl).text(data.title || "Conversation");
      const count = Array.isArray(data.turns) ? data.turns.length : 0;
      if (activeSubtitleEl) {
        const dt = data.lastUpdatedUtc ? new Date(data.lastUpdatedUtc).toLocaleString() : "";
        $(activeSubtitleEl).text(`${count} ${count === 1 ? "message" : "messages"}${dt ? ` · Last updated ${dt}` : ""}`);
      }

      (data.turns || []).forEach((turn) => {
        appendMessage("user", turn.questionRedacted || "");
        if (turn.status === "Completed" && turn.answerRedacted) {
          appendMessage("assistant", turn.answerRedacted, {
            meta: {
              provider: turn.provider,
              model: turn.model,
              latencyMilliseconds: turn.latencyMilliseconds,
              inputTokens: turn.inputTokens,
              outputTokens: turn.outputTokens
            },
            toolCalls: turn.toolCalls || []
          });
          conversationHistory.push({ role: "user", content: turn.questionRedacted || "" });
          conversationHistory.push({ role: "assistant", content: turn.answerRedacted });
        } else {
          const errText = turn.safeFailureCode
            ? `This turn ended with status "${turn.status}" (${turn.safeFailureCode}).`
            : `This turn ended with status "${turn.status}".`;
          appendMessage("assistant", errText, { isError: true, toolCalls: turn.toolCalls || [] });
        }
      });

      if (conversationHistory.length > 12) {
        conversationHistory = conversationHistory.slice(-12);
      }

      renderSessionList();
      scrollToBottom();
      if (input && isReady) input.focus();
    } catch {
      loading.remove();
      showError("Network error while loading conversation history.");
      clearMessages(true);
    }
  }

  async function deleteSession(sessionId) {
    if (!sessionId || !deleteSessionUrlTemplate) return;
    if (!window.confirm("Delete this entire conversation thread?")) return;

    showError("");
    try {
      const url = deleteSessionUrlTemplate.replace("__ID__", encodeURIComponent(sessionId));
      const response = await fetch(url, {
        method: "POST",
        headers: {
          "RequestVerificationToken": getAntiForgeryToken(),
          "Accept": "application/json"
        }
      });

      const data = await response.json().catch(() => null);
      if (!response.ok) {
        showError(data?.errorMessage || "Could not delete this conversation.");
        return;
      }

      sessions = sessions.filter((s) => s.sessionId.toLowerCase() !== sessionId.toLowerCase());
      if (activeSessionId && activeSessionId.toLowerCase() === sessionId.toLowerCase()) {
        startNewChat();
      } else {
        renderSessionList();
      }
    } catch {
      showError("Network error while deleting conversation.");
    }
  }

  async function submitQuestion(questionText) {
    const trimmed = String(questionText ?? "").trim();
    if (!trimmed || isBusy || !isReady) return;

    showError("");
    appendMessage("user", trimmed);
    if (input) input.value = "";

    const historySnapshot = conversationHistory.slice(-6);
    const typingEl = appendTypingIndicator();
    setBusy(true);

    try {
      const response = await fetch(askUrl, {
        method: "POST",
        headers: {
          "Content-Type": "application/json",
          "RequestVerificationToken": getAntiForgeryToken()
        },
        body: JSON.stringify({
          sessionId: activeSessionId,
          question: trimmed,
          history: historySnapshot
        })
      });

      const data = await response.json().catch(() => null);
      typingEl.remove();

      if (!response.ok || !data) {
        const msg = data?.errorMessage || `Request failed (HTTP ${response.status}). Please try again.`;
        appendMessage("assistant", msg, { isError: true });
        showError(msg);
        return;
      }

      if (data.sessionId) {
        const isFirstTurn = !activeSessionId;
        activeSessionId = data.sessionId;
        updateUrlForSession(activeSessionId);
        if (isFirstTurn && activeTitleEl) {
          $(activeTitleEl).text(data.title || "Conversation");
        }
        upsertSessionSummary(data.sessionId, data.title, data.startedUtc, data.status);
        const sessionObj = sessions.find((s) => s.sessionId.toLowerCase() === data.sessionId.toLowerCase());
        if (activeSubtitleEl && sessionObj) {
          $(activeSubtitleEl).text(`${sessionObj.turnCount} ${sessionObj.turnCount === 1 ? "message" : "messages"} · Saved automatically`);
        }
      }

      if (data.status === "Completed" && data.answer) {
        appendMessage("assistant", data.answer, {
          meta: {
            provider: data.provider,
            model: data.model,
            latencyMilliseconds: data.latencyMilliseconds,
            inputTokens: data.inputTokens,
            outputTokens: data.outputTokens
          },
          toolCalls: data.toolCalls || []
        });
        conversationHistory.push({ role: "user", content: trimmed });
        conversationHistory.push({ role: "assistant", content: data.answer });
        if (conversationHistory.length > 12) {
          conversationHistory = conversationHistory.slice(-12);
        }
      } else {
        const msg = data.errorMessage || "The AI Assistant could not complete this request.";
        appendMessage("assistant", msg, { isError: true, toolCalls: data.toolCalls || [] });
      }
    } catch {
      typingEl.remove();
      const msg = "Network error while contacting the server. Please check your connection and try again.";
      appendMessage("assistant", msg, { isError: true });
      showError(msg);
    } finally {
      setBusy(false);
      if (input && isReady) input.focus();
    }
  }

  // Event wiring
  $(sidebarToggleBtn).on("click", () => {
    const isCollapsed = $(root).hasClass("is-sidebar-collapsed");
    setSidebarOpen(isCollapsed);
  });

  $(sidebarCloseBtn).on("click", () => setSidebarOpen(false));
  $(sidebarBackdrop).on("click", () => setSidebarOpen(false, false));

  $(newChatBtn).on("click", startNewChat);
  $(newChatSideBtn).on("click", startNewChat);

  $(searchInput).on("input", renderSessionList);

  $(sessionListEl).on("click", (e) => {
    const deleteBtn = e.target.closest("[data-delete-session]");
    if (deleteBtn) {
      e.stopPropagation();
      deleteSession($(deleteBtn).attr("data-delete-session"));
      return;
    }

    const openBtn = e.target.closest("[data-open-session]");
    if (openBtn) {
      openSession($(openBtn).attr("data-open-session"));
    }
  });

  $(form).on("submit", (e) => {
    e.preventDefault();
    submitQuestion(input?.value);
  });

  $(input).on("keydown", (e) => {
    if (e.key === "Enter" && !e.shiftKey) {
      e.preventDefault();
      submitQuestion(input.value);
    }
  });

  $(document).find('.ai-chip').toArray().forEach((chip) => {
    $(chip).on("click", () => {
      const prompt = $(chip).attr("data-prompt");
      if (prompt) submitQuestion(prompt);
    });
  });

  // Initialize sidebar preference (collapsed by default on mobile)
  const savedSidebarPref = safeStorageGet(SIDEBAR_PREF_KEY);
  if (isMobileViewport()) {
    setSidebarOpen(false, false);
  } else if (savedSidebarPref === "false") {
    setSidebarOpen(false, false);
  } else {
    setSidebarOpen(true, false);
  }

  renderSessionList();

  // Resume the requested URL session, or automatically restore where the user left off!
  const urlParams = new URLSearchParams(window.location.search);
  const explicitNew = urlParams.get("new") === "1";
  if (initialActiveSessionId) {
    openSession(initialActiveSessionId, false);
  } else if (!explicitNew) {
    const lastId = safeStorageGet(LAST_SESSION_KEY);
    if (lastId && sessions.some((s) => s.sessionId.toLowerCase() === lastId.toLowerCase())) {
      openSession(lastId, false);
    }
  }
})();
