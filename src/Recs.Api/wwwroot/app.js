const CATEGORIES = [
  "Sports", "Pub", "Seafood", "Cafe", "Live Music",
  "Arts & Culture", "Cinema", "Comedy", "Pizza", "Bar", "British", "Market"
];

const state = {
  selectedCategories: new Set(["Sports", "Pub", "Seafood"]),
  recFilter: "",
  browseOffset: 0,
  browseLimit: 12,
  browseTotal: 0
};

const $ = (id) => document.getElementById(id);

function showToast(message) {
  const el = $("toast");
  el.textContent = message;
  el.classList.add("visible");
  clearTimeout(showToast._timer);
  showToast._timer = setTimeout(() => el.classList.remove("visible"), 3000);
}

function escapeHtml(value) {
  return String(value ?? "")
    .replaceAll("&", "&amp;")
    .replaceAll("<", "&lt;")
    .replaceAll(">", "&gt;")
    .replaceAll('"', "&quot;");
}

function formatEventDate(startIso, endIso) {
  if (!startIso) return "";
  const start = new Date(startIso);
  const dateFmt = new Intl.DateTimeFormat("en-GB", {
    weekday: "short", day: "numeric", month: "short", hour: "2-digit", minute: "2-digit"
  });
  let text = dateFmt.format(start);
  if (endIso) {
    const end = new Date(endIso);
    const sameDay = start.toDateString() === end.toDateString();
    if (sameDay && end > start) {
      const timeFmt = new Intl.DateTimeFormat("en-GB", { hour: "2-digit", minute: "2-digit" });
      text += ` – ${timeFmt.format(end)}`;
    } else if (!sameDay) {
      const shortDate = new Intl.DateTimeFormat("en-GB", { day: "numeric", month: "short" });
      text += ` → ${shortDate.format(end)}`;
    }
  }
  return text;
}

function renderCategoryChips() {
  const container = $("categoryChips");
  container.innerHTML = "";
  for (const cat of CATEGORIES) {
    const btn = document.createElement("button");
    btn.type = "button";
    btn.className = "chip" + (state.selectedCategories.has(cat) ? " selected" : "");
    btn.textContent = cat;
    btn.addEventListener("click", () => {
      if (state.selectedCategories.has(cat)) state.selectedCategories.delete(cat);
      else state.selectedCategories.add(cat);
      btn.classList.toggle("selected");
    });
    container.appendChild(btn);
  }
}

function getLocationInputs() {
  const lat = parseFloat($("latInput").value);
  const lon = parseFloat($("lonInput").value);
  const maxDistanceKm = parseFloat($("distanceSlider").value);
  return {
    lat: Number.isFinite(lat) ? lat : null,
    lon: Number.isFinite(lon) ? lon : null,
    maxDistanceKm: Number.isFinite(maxDistanceKm) ? maxDistanceKm : 10
  };
}

async function loadCatalogStats() {
  try {
    const [allRes, eventsRes] = await Promise.all([
      fetch("/items?limit=1"),
      fetch("/items?type=Event&upcomingOnly=true&limit=1")
    ]);
    const allData = await allRes.json();
    const eventsData = await eventsRes.json();
    const venuesCount = Math.max(0, (allData.total ?? 0) - (eventsData.total ?? 0));
    $("catalogStats").textContent = `${venuesCount} venues · ${eventsData.total ?? 0} upcoming events`;
  } catch {
    $("catalogStats").textContent = "API offline";
  }
}

async function loadUserProfile() {
  const userId = $("userIdInput").value.trim();
  if (!userId) return;

  try {
    const res = await fetch(`/users/${encodeURIComponent(userId)}`);
    if (res.status === 404) {
      showToast(`New user '${userId}' — click Save Preferences to create profile`);
      await fetchRecommendations();
      return;
    }
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    const profile = await res.json();

    if (profile.homeLocation) {
      $("latInput").value = profile.homeLocation.latitude;
      $("lonInput").value = profile.homeLocation.longitude;
      $("townPreset").value = "custom";
    }
    if (profile.preferences) {
      state.selectedCategories = new Set(profile.preferences.preferredCategories ?? []);
      renderCategoryChips();
      $("tagsInput").value = (profile.preferences.preferredTags ?? []).join(", ");
      if (profile.preferences.maxTravelDistanceKm) {
        $("distanceSlider").value = Math.min(45, Math.round(profile.preferences.maxTravelDistanceKm));
        $("distanceValue").textContent = `${$("distanceSlider").value} km`;
      }
    }
    showToast(`Loaded profile for ${profile.id}`);
    await fetchRecommendations();
  } catch (err) {
    showToast(`Could not load profile: ${err.message}`);
  }
}

async function savePreferences() {
  const userId = $("userIdInput").value.trim();
  if (!userId) {
    showToast("Enter a User ID first");
    return;
  }

  const { lat, lon, maxDistanceKm } = getLocationInputs();
  const preferredTags = $("tagsInput").value
    .split(",")
    .map((t) => t.trim())
    .filter(Boolean);

  const payload = {
    username: userId,
    homeLocation: lat !== null && lon !== null ? { latitude: lat, longitude: lon } : null,
    preferredCategories: Array.from(state.selectedCategories),
    preferredTags,
    maxTravelDistanceKm: maxDistanceKm
  };

  try {
    const res = await fetch(`/users/${encodeURIComponent(userId)}/preferences`, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(payload)
    });
    if (!res.ok) {
      const err = await res.json().catch(() => ({}));
      throw new Error(err.error || `HTTP ${res.status}`);
    }
    showToast(`Preferences saved for ${userId}`);
    await fetchRecommendations();
  } catch (err) {
    showToast(`Error saving preferences: ${err.message}`);
  }
}

function buildItemCard(item, meta = {}) {
  const isEvent = item.type === "Event";
  const card = document.createElement("article");
  card.className = "card";

  const tagsHtml = (item.tags ?? []).slice(0, 6)
    .map((t) => `<span class="tag">${escapeHtml(t)}</span>`)
    .join("");

  const eventBanner = isEvent && item.eventStart
    ? `<div class="event-date">📅 ${escapeHtml(formatEventDate(item.eventStart, item.eventEnd))}</div>`
    : "";

  const distBadge = meta.distanceKm !== undefined && meta.distanceKm !== null
    ? `<span class="badge badge-distance">${meta.distanceKm} km</span>`
    : "";

  const sourceBadge = meta.source
    ? `<span class="badge badge-source">${escapeHtml(meta.source)}</span>`
    : "";

  const scoreLabel = meta.score !== undefined
    ? `<span class="score-text">Score ${Number(meta.score).toFixed(2)}</span>`
    : `<span class="score-text">${escapeHtml(item.priceTier)}</span>`;

  card.innerHTML = `
    <div class="card-badges">
      <span class="badge ${isEvent ? "badge-event" : "badge-restaurant"}">${escapeHtml(item.type)}</span>
      <span class="badge badge-category">${escapeHtml(item.category)}</span>
      ${sourceBadge}
      ${distBadge}
    </div>
    <h3>${escapeHtml(item.name)}</h3>
    ${eventBanner}
    ${item.description ? `<p class="card-desc">${escapeHtml(item.description)}</p>` : ""}
    ${tagsHtml ? `<div class="tag-row">${tagsHtml}</div>` : ""}
    <div class="card-footer">
      ${scoreLabel}
      <div class="stars" title="Rate this item (1–5)">
        ${[1, 2, 3, 4, 5].map((n) => `<button type="button" class="star-btn" data-score="${n}" aria-label="Rate ${n} stars">★</button>`).join("")}
      </div>
    </div>
  `;

  const starButtons = card.querySelectorAll(".star-btn");
  starButtons.forEach((btn) => {
    btn.addEventListener("mouseenter", () => {
      const val = Number(btn.dataset.score);
      starButtons.forEach((b) => b.classList.toggle("lit", Number(b.dataset.score) <= val));
    });
    btn.addEventListener("click", () => rateItem(item.id, item.name, Number(btn.dataset.score)));
  });
  card.querySelector(".stars").addEventListener("mouseleave", () => {
    starButtons.forEach((b) => b.classList.remove("lit"));
  });

  return card;
}

async function rateItem(itemId, itemName, score) {
  const userId = $("userIdInput").value.trim() || "iom-local";
  try {
    const res = await fetch("/rate", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ userId, itemId, score })
    });
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    showToast(`Rated "${itemName}" ${score}/5 ★ — refreshing recommendations`);
    await fetchRecommendations();
  } catch (err) {
    showToast(`Rating failed: ${err.message}`);
  }
}

async function fetchRecommendations() {
  const userId = $("userIdInput").value.trim() || "iom-local";
  const n = $("recCountSelect").value;
  const { lat, lon, maxDistanceKm } = getLocationInputs();
  const params = new URLSearchParams({ n });
  if (state.recFilter) params.set("itemType", state.recFilter);
  if (lat !== null && lon !== null) {
    params.set("lat", String(lat));
    params.set("lon", String(lon));
    params.set("maxDistanceKm", String(maxDistanceKm));
  }

  const grid = $("recsGrid");
  grid.innerHTML = `<div class="empty-state">Loading recommendations…</div>`;

  try {
    const res = await fetch(`/recommendations/${encodeURIComponent(userId)}?${params}`);
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    const data = await res.json();

    grid.innerHTML = "";
    if (!data.length) {
      grid.innerHTML = `<div class="empty-state">No recommendations matched this radius/filter. Try increasing Max Travel Distance or switching categories.</div>`;
      return;
    }

    for (const entry of data) {
      grid.appendChild(buildItemCard(entry.item, {
        score: entry.score,
        source: entry.source,
        distanceKm: entry.distanceKm
      }));
    }
  } catch (err) {
    grid.innerHTML = `<div class="empty-state">Failed to load recommendations: ${escapeHtml(err.message)}</div>`;
  }
}

async function fetchBrowse() {
  const params = new URLSearchParams({
    limit: String(state.browseLimit),
    offset: String(state.browseOffset)
  });

  const search = $("browseSearch").value.trim();
  const type = $("browseType").value;
  const upcomingOnly = $("browseUpcoming").checked;
  const nearbyOnly = $("browseNearby").checked;

  if (search) params.set("search", search);
  if (type) params.set("type", type);
  if (upcomingOnly) params.set("upcomingOnly", "true");
  if (nearbyOnly) {
    const { lat, lon, maxDistanceKm } = getLocationInputs();
    if (lat !== null && lon !== null) {
      params.set("lat", String(lat));
      params.set("lon", String(lon));
      params.set("maxDistanceKm", String(maxDistanceKm));
    }
  }

  const grid = $("browseGrid");
  grid.innerHTML = `<div class="empty-state">Searching catalog…</div>`;

  try {
    const res = await fetch(`/items?${params}`);
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    const page = await res.json();
    state.browseTotal = page.total;

    $("browseMeta").textContent = `Showing ${page.items.length} of ${page.total} matching items`;
    const currentPage = Math.floor(state.browseOffset / state.browseLimit) + 1;
    const totalPages = Math.max(1, Math.ceil(page.total / state.browseLimit));
    $("pageIndicator").textContent = `Page ${currentPage} of ${totalPages}`;
    $("prevPageBtn").disabled = state.browseOffset <= 0;
    $("nextPageBtn").disabled = state.browseOffset + state.browseLimit >= page.total;

    grid.innerHTML = "";
    if (!page.items.length) {
      grid.innerHTML = `<div class="empty-state">No items matched your search criteria.</div>`;
      return;
    }

    for (const item of page.items) {
      grid.appendChild(buildItemCard(item));
    }
  } catch (err) {
    grid.innerHTML = `<div class="empty-state">Browse failed: ${escapeHtml(err.message)}</div>`;
  }
}

async function handleSubmitEvent(e) {
  e.preventDefault();
  const startRaw = $("evStart").value;
  const endRaw = $("evEnd").value;

  const payload = {
    name: $("evName").value.trim(),
    category: $("evCategory").value,
    priceTier: $("evPrice").value,
    location: {
      latitude: parseFloat($("evLat").value),
      longitude: parseFloat($("evLon").value)
    },
    eventStart: new Date(startRaw).toISOString(),
    eventEnd: endRaw ? new Date(endRaw).toISOString() : null,
    tags: $("evTags").value.split(",").map((t) => t.trim()).filter(Boolean),
    description: $("evDesc").value.trim() || null
  };

  try {
    const res = await fetch("/events", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(payload)
    });
    if (!res.ok) {
      const err = await res.json().catch(() => ({}));
      throw new Error(err.error || `HTTP ${res.status}`);
    }
    const created = await res.json();
    showToast(`Published "${created.name}"!`);
    $("submitEventForm").reset();
    initDefaultEventTimes();
    await loadCatalogStats();
    await fetchRecommendations();
  } catch (err) {
    showToast(`Failed to publish event: ${err.message}`);
  }
}

function initDefaultEventTimes() {
  const start = new Date(Date.now() + 2 * 24 * 60 * 60 * 1000);
  start.setMinutes(0, 0, 0);
  const end = new Date(start.getTime() + 2 * 60 * 60 * 1000);
  const toLocalInput = (d) => new Date(d.getTime() - d.getTimezoneOffset() * 60000).toISOString().slice(0, 16);
  $("evStart").value = toLocalInput(start);
  $("evEnd").value = toLocalInput(end);
}

function wireEvents() {
  $("townPreset").addEventListener("change", (e) => {
    if (e.target.value === "custom") return;
    const [lat, lon] = e.target.value.split(",");
    $("latInput").value = lat;
    $("lonInput").value = lon;
    fetchRecommendations();
  });

  $("evGroundPreset").addEventListener("change", (e) => {
    const [lat, lon] = e.target.value.split(",");
    $("evLat").value = lat;
    $("evLon").value = lon;
  });

  $("distanceSlider").addEventListener("input", (e) => {
    $("distanceValue").textContent = `${e.target.value} km`;
  });

  $("savePrefsBtn").addEventListener("click", savePreferences);
  $("refreshRecsBtn").addEventListener("click", fetchRecommendations);
  $("loadUserBtn").addEventListener("click", loadUserProfile);
  $("recCountSelect").addEventListener("change", fetchRecommendations);

  document.querySelectorAll(".tab").forEach((tabBtn) => {
    tabBtn.addEventListener("click", () => {
      document.querySelectorAll(".tab").forEach((b) => b.classList.remove("active"));
      document.querySelectorAll(".tab-panel").forEach((p) => p.classList.remove("active"));
      tabBtn.classList.add("active");
      $(`tab-${tabBtn.dataset.tab}`).classList.add("active");
      if (tabBtn.dataset.tab === "browse") fetchBrowse();
    });
  });

  document.querySelectorAll("#recFilters .pill").forEach((pill) => {
    pill.addEventListener("click", () => {
      document.querySelectorAll("#recFilters .pill").forEach((p) => p.classList.remove("active"));
      pill.classList.add("active");
      state.recFilter = pill.dataset.filter;
      fetchRecommendations();
    });
  });

  $("browseSearchBtn").addEventListener("click", () => {
    state.browseOffset = 0;
    fetchBrowse();
  });
  $("browseSearch").addEventListener("keydown", (e) => {
    if (e.key === "Enter") {
      state.browseOffset = 0;
      fetchBrowse();
    }
  });
  $("browseType").addEventListener("change", () => { state.browseOffset = 0; fetchBrowse(); });
  $("browseUpcoming").addEventListener("change", () => { state.browseOffset = 0; fetchBrowse(); });
  $("browseNearby").addEventListener("change", () => { state.browseOffset = 0; fetchBrowse(); });

  $("prevPageBtn").addEventListener("click", () => {
    state.browseOffset = Math.max(0, state.browseOffset - state.browseLimit);
    fetchBrowse();
  });
  $("nextPageBtn").addEventListener("click", () => {
    if (state.browseOffset + state.browseLimit < state.browseTotal) {
      state.browseOffset += state.browseLimit;
      fetchBrowse();
    }
  });

  $("submitEventForm").addEventListener("submit", handleSubmitEvent);
}

renderCategoryChips();
initDefaultEventTimes();
wireEvents();
loadCatalogStats();
loadUserProfile();
