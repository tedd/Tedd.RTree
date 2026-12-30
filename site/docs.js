(() => {
  const sidebar = document.getElementById("docs-sidebar");
  const menuToggle = document.getElementById("docs-menu-toggle");
  const searchInput = document.getElementById("docs-search");
  const searchStatus = document.getElementById("docs-search-status");
  const navLinks = Array.from(document.querySelectorAll(".docs-nav-list a"));
  const navGroups = Array.from(document.querySelectorAll(".docs-nav-group"));
  const sections = Array.from(document.querySelectorAll(".docs-section[id]"));

  // Mobile drawer toggle
  const closeDrawer = () => {
    if (!sidebar || !menuToggle || !sidebar.classList.contains("open")) return;
    sidebar.classList.remove("open");
    menuToggle.setAttribute("aria-expanded", "false");
    menuToggle.textContent = "☰ Documentation menu";
  };

  if (menuToggle && sidebar) {
    menuToggle.addEventListener("click", () => {
      const open = sidebar.classList.toggle("open");
      menuToggle.setAttribute("aria-expanded", String(open));
      menuToggle.textContent = open ? "✕ Close menu" : "☰ Documentation menu";
    });

    navLinks.forEach((link) => {
      link.addEventListener("click", closeDrawer);
    });

    document.addEventListener("keydown", (e) => {
      if (e.key === "Escape") closeDrawer();
    });
  }

  // Shared clipboard helper with selection fallback
  async function copyWithFeedback(btn, text, fallbackEl) {
    const original = btn.dataset.originalLabel || btn.textContent || "Copy";
    btn.dataset.originalLabel = original;
    try {
      await navigator.clipboard.writeText(text);
      btn.textContent = "Copied";
      btn.classList.add("copied");
    } catch {
      btn.textContent = "Select";
      if (fallbackEl) {
        const range = document.createRange();
        range.selectNodeContents(fallbackEl);
        const sel = window.getSelection();
        sel?.removeAllRanges();
        sel?.addRange(range);
      }
    }
    window.clearTimeout(Number(btn.dataset.copyTimer || 0));
    const timer = window.setTimeout(() => {
      btn.textContent = original;
      btn.classList.remove("copied");
    }, 1700);
    btn.dataset.copyTimer = String(timer);
  }

  // Copy buttons inside every code block
  document.querySelectorAll(".code-copy-btn").forEach((btn) => {
    btn.addEventListener("click", () => {
      const container = btn.closest(".docs-code");
      const codeEl = container?.querySelector("pre code");
      if (!codeEl) return;
      copyWithFeedback(btn, codeEl.textContent || "", codeEl);
    });
  });

  // Copy buttons inside install command widgets
  document.querySelectorAll(".install-command button[data-copy]").forEach((btn) => {
    btn.addEventListener("click", () => {
      const text = btn.getAttribute("data-copy") || "";
      const codeEl = btn.closest(".install-command")?.querySelector("code");
      copyWithFeedback(btn, text, codeEl);
    });
  });

  // Interactive code tabs with keyboard arrow support
  document.querySelectorAll(".code-tabs").forEach((tabs) => {
    const buttons = Array.from(tabs.querySelectorAll(".code-tab-btn"));
    const panels = Array.from(tabs.querySelectorAll(".code-tab-panel"));
    const activate = (idx) => {
      buttons.forEach((b, i) => {
        const selected = i === idx;
        b.setAttribute("aria-selected", String(selected));
        b.tabIndex = selected ? 0 : -1;
      });
      panels.forEach((p, i) => p.classList.toggle("active", i === idx));
    };

    buttons.forEach((btn, idx) => {
      btn.tabIndex = btn.getAttribute("aria-selected") === "true" ? 0 : -1;
      btn.addEventListener("click", () => activate(idx));
      btn.addEventListener("keydown", (e) => {
        if (e.key !== "ArrowLeft" && e.key !== "ArrowRight") return;
        e.preventDefault();
        const next = (idx + (e.key === "ArrowRight" ? 1 : buttons.length - 1)) % buttons.length;
        activate(next);
        buttons[next].focus();
      });
    });
  });

  // Build search index from sidebar label + keywords + corresponding section text
  const sectionById = new Map(sections.map((s) => [s.id, s]));
  const linkMeta = navLinks.map((a) => {
    const id = (a.getAttribute("href") || "").replace(/^#/, "");
    const sec = sectionById.get(id);
    const keywords = (a.dataset.keywords || "").toLowerCase();
    const label = (a.textContent || "").toLowerCase();
    const body = sec ? (sec.textContent || "").toLowerCase() : "";
    return { a, li: a.closest("li"), id, sec, haystack: `${label} ${keywords} ${body}` };
  });

  function applyFilter(rawQuery) {
    const q = rawQuery.trim().toLowerCase();
    const terms = q ? q.split(/\s+/).filter(Boolean) : [];
    let matches = 0;

    linkMeta.forEach(({ li, sec, haystack }) => {
      const hit = terms.length === 0 || terms.every((t) => haystack.includes(t));
      if (li) li.classList.toggle("hidden", !hit);
      if (sec) sec.classList.toggle("search-match", terms.length > 0 && hit);
      if (hit) matches++;
    });

    navGroups.forEach((group) => {
      const visibleCount = group.querySelectorAll("li:not(.hidden)").length;
      group.classList.toggle("hidden", visibleCount === 0);
    });

    if (searchStatus) {
      if (!q) {
        searchStatus.textContent = "";
      } else if (matches === 0) {
        searchStatus.textContent = "No matching sections found.";
      } else {
        searchStatus.textContent = `${matches} matching section${matches === 1 ? "" : "s"}`;
      }
    }
  }

  if (searchInput) {
    searchInput.addEventListener("input", () => applyFilter(searchInput.value));
    searchInput.addEventListener("keydown", (e) => {
      if (e.key === "Escape") {
        searchInput.value = "";
        applyFilter("");
        searchInput.blur();
      } else if (e.key === "Enter") {
        const firstVisible = navLinks.find((a) => !a.closest("li")?.classList.contains("hidden"));
        if (firstVisible) {
          firstVisible.click();
          firstVisible.focus();
        }
      }
    });

    // Press '/' anywhere outside form controls to focus docs search
    document.addEventListener("keydown", (e) => {
      const activeTag = document.activeElement?.tagName;
      const editable = document.activeElement instanceof HTMLElement && document.activeElement.isContentEditable;
      if (
        e.key === "/" &&
        !e.ctrlKey &&
        !e.metaKey &&
        !e.altKey &&
        activeTag !== "INPUT" &&
        activeTag !== "TEXTAREA" &&
        activeTag !== "SELECT" &&
        !editable
      ) {
        e.preventDefault();
        searchInput.focus();
        searchInput.select();
      }
    });
  }

  // Scrollspy active link highlighting
  if (sections.length > 0) {
    const linkById = new Map(
      navLinks.map((a) => [(a.getAttribute("href") || "").replace(/^#/, ""), a]),
    );
    let currentId = sections[0].id;

    const setActive = (id) => {
      if (!id || !linkById.has(id)) return;
      currentId = id;
      navLinks.forEach((a) => a.classList.remove("active"));
      linkById.get(id)?.classList.add("active");
    };

    if ("IntersectionObserver" in window) {
      const observer = new IntersectionObserver(
        (entries) => {
          const visible = entries
            .filter((entry) => entry.isIntersecting)
            .sort((a, b) => a.boundingClientRect.top - b.boundingClientRect.top);
          if (visible.length > 0) {
            setActive(visible[0].target.id);
          }
        },
        { rootMargin: "-90px 0px -65% 0px", threshold: 0.01 },
      );

      sections.forEach((sec) => observer.observe(sec));
    }

    window.addEventListener("hashchange", () => {
      setActive(window.location.hash.replace(/^#/, ""));
    });

    setActive(window.location.hash.replace(/^#/, "") || currentId);
  }
})();
