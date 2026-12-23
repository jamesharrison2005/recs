const CATEGORIES = [
  "Cycling", "Sports", "Outdoor & Walking", "Watersports", "Sports & Fitness",
  "Golf", "Swimming", "Climbing", "Heritage & Museums", "Attractions",
  "Pub", "Seafood", "Cafe", "Live Music", "Arts & Culture", "Cinema", "Bar", "Market"
];

const state = {
  currentUser: null,
  selectedCategories: new Set(["Cycling", "Sports", "Pub", "Seafood"]),
  travelMode: "Drive",
  recFilter: "",
  thisWeekendOnly: false,
  lastRecommendations: [],
  browseOffset: 0,
  browseLimit: 12,
  browseTotal: 0,
  map: null,
  mapLayer: null
};

const $ = (id) => document.getElementById(id);

function getActiveUserId() {
  return state.currentUser?.id || $("userIdInput").value.trim() || "iom-local";
}

function updateAuthUi() {
  const demoControls = $("demoPersonaControls");
  const accountBar = $("authAccountBar");
  const badge = $("authUserBadge");
  const organiserBanner = $("organiserStatusBanner");

  if (state.currentUser) {
    demoControls.classList.add("hidden");
    accountBar.classList.remove("hidden");
    badge.textContent = `${state.currentUser.username} · ${state.currentUser.role}`;
    $("userIdInput").value = state.currentUser.id;

    if (organiserBanner) {
      const isOrg = state.currentUser.role === "Organiser" || state.currentUser.role === "Admin";
      organiserBanner.classList.remove("hidden");
      organiserBanner.textContent = isOrg
        ? `Signed in as ${state.currentUser.username} (${state.currentUser.role}) — submitted & imported events publish immediately as Verified Organiser.`
        : `Signed in as ${state.currentUser.username} (Member) — events you submit are attributed to your account.`;
    }
  } else {
    demoControls.classList.remove("hidden");
    accountBar.classList.add("hidden");
    badge.textContent = "";
    if (organiserBanner) {
      organiserBanner.classList.add("hidden");
      organiserBanner.textContent = "";
    }
  }
}

function applyProfileToSidebar(profile) {
  if (!profile) return;
  if (profile.homeLocation) {
    $("latInput").value = profile.homeLocation.latitude;
    $("lonInput").value = profile.homeLocation.longitude;
    $("townPreset").value = "custom";
    loadCurrentWeather();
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
}

function openAuthModal(mode = "login") {
  $("authModal").classList.remove("hidden");
  setAuthModalMode(mode);
  clearAuthError();
}

function closeAuthModal() {
  $("authModal").classList.add("hidden");
  clearAuthError();
}

function setAuthModalMode(mode) {
  const isLogin = mode === "login";
  $("loginForm").classList.toggle("hidden", !isLogin);
  $("registerForm").classList.toggle("hidden", isLogin);
  $("authModalTitle").textContent = isLogin ? "Sign In to Recs" : "Create Account";
  document.querySelectorAll(".modal-tab").forEach((btn) => {
    btn.classList.toggle("active", btn.dataset.authMode === mode);
  });
  clearAuthError();
}

function showAuthError(message) {
  const el = $("authError");
  el.textContent = message;
  el.classList.remove("hidden");
}

function clearAuthError() {
  const el = $("authError");
  el.textContent = "";
  el.classList.add("hidden");
}

async function initAuthSession() {
  try {
    const res = await fetch("/auth/me");
    if (res.ok) {
      state.currentUser = await res.json();
      updateAuthUi();
      applyProfileToSidebar(state.currentUser);
      await fetchRecommendations();
      return;
    }
  } catch {
    // Fall back to demo persona mode if offline
  }

  state.currentUser = null;
  updateAuthUi();
  await loadUserProfile();
}

async function handleLoginSubmit(e) {
  e.preventDefault();
  clearAuthError();

  const payload = {
    identifier: $("loginIdentifier").value.trim(),
    password: $("loginPassword").value
  };

  try {
    const res = await fetch("/auth/login", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(payload)
    });
    const data = await res.json().catch(() => ({}));
    if (!res.ok) {
      showAuthError(data.error || `Sign in failed (HTTP ${res.status})`);
      return;
    }

    state.currentUser = data;
    $("loginForm").reset();
    closeAuthModal();
    updateAuthUi();
    applyProfileToSidebar(data);
    showToast(`Welcome back, ${data.username}!`);
    await fetchRecommendations();
    if ($("tab-ratings").classList.contains("active")) {
      await fetchMyRatings();
    }
  } catch (err) {
    showAuthError(`Sign in failed: ${err.message}`);
  }
}

async function handleRegisterSubmit(e) {
  e.preventDefault();
  clearAuthError();

  const { lat, lon } = getLocationInputs();
  const organiserCode = $("regOrganiserCode").value.trim();
  const payload = {
    username: $("regUsername").value.trim(),
    email: $("regEmail").value.trim(),
    password: $("regPassword").value,
    organiserCode: organiserCode || null,
    homeLocation: lat !== null && lon !== null ? { latitude: lat, longitude: lon } : null
  };

  try {
    const res = await fetch("/auth/register", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(payload)
    });
    const data = await res.json().catch(() => ({}));
    if (!res.ok) {
      showAuthError(data.error || `Registration failed (HTTP ${res.status})`);
      return;
    }

    state.currentUser = data;
    $("registerForm").reset();
    closeAuthModal();
    updateAuthUi();
    applyProfileToSidebar(data);
    showToast(`Account created — welcome, ${data.username} (${data.role})!`);
    await fetchRecommendations();
  } catch (err) {
    showAuthError(`Registration failed: ${err.message}`);
  }
}

async function handleLogout() {
  try {
    await fetch("/auth/logout", { method: "POST" });
  } catch {
    // Clear local state regardless
  }
  state.currentUser = null;
  $("personaPreset").value = "iom-local";
  $("userIdInput").value = "iom-local";
  updateAuthUi();
  showToast("Signed out — switched to Cold-Start demo mode");
  await loadUserProfile();
}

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

function parseDescriptionAndLink(rawDescription) {
  if (!rawDescription) return { text: "", url: null };
  const match = rawDescription.match(/(?:\|\s*)?More info:\s*(https?:\/\/\S+)/i);
  if (!match) return { text: rawDescription, url: null };
  return {
    text: rawDescription.replace(match[0], "").trim().replace(/\|\s*$/, "").trim(),
    url: match[1]
  };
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

function formatItemType(type) {
  return type === "Restaurant" ? "Venue" : String(type ?? "");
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
  const maxTravelMinutesRaw = $("maxMinutesSelect").value;
  return {
    lat: Number.isFinite(lat) ? lat : null,
    lon: Number.isFinite(lon) ? lon : null,
    maxDistanceKm: Number.isFinite(maxDistanceKm) ? maxDistanceKm : 10,
    maxTravelMinutes: maxTravelMinutesRaw ? parseInt(maxTravelMinutesRaw, 10) : null
  };
}

async function loadCurrentWeather() {
  const banner = $("weatherBanner");
  if (!banner) return;

  const { lat, lon } = getLocationInputs();
  const params = new URLSearchParams();
  if (lat !== null && lon !== null) {
    params.set("lat", String(lat));
    params.set("lon", String(lon));
  }

  try {
    const res = await fetch(`/weather?${params}`);
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    const w = await res.json();
    if (!w.available) {
      banner.className = "weather-banner";
      banner.textContent = "Live Isle of Man weather unavailable";
      return;
    }

    banner.className = "weather-banner" + (w.isPoorOutdoorWeather ? " weather-poor" : "");
    const hint = w.isPoorOutdoorWeather
      ? "Rainy/windy — Smart Weather Boost favours indoor spots"
      : w.isGoodOutdoorWeather
        ? "Good conditions — outdoor trails & activities boosted"
        : "Mild island weather";

    banner.innerHTML = `
      <strong>${escapeHtml(w.icon)} ${w.temperatureC}°C · ${escapeHtml(w.summary)} · ${w.windSpeedKmh} km/h wind</strong>
      <span class="weather-hint">${escapeHtml(hint)}</span>
    `;
  } catch {
    banner.className = "weather-banner";
    banner.textContent = "Live weather offline";
  }
}

async function loadCatalogStats() {
  try {
    const [venuesRes, activitiesRes, eventsRes, healthRes] = await Promise.all([
      fetch("/items?type=Restaurant&limit=1"),
      fetch("/items?type=Activity&limit=1"),
      fetch("/items?type=Event&upcomingOnly=true&limit=1"),
      fetch("/health")
    ]);
    const venuesData = await venuesRes.json();
    const activitiesData = await activitiesRes.json();
    const eventsData = await eventsRes.json();
    const healthData = healthRes.ok ? await healthRes.json() : {};
    const mlLabel = healthData.modelLoaded ? " · ML Active" : "";
    $("catalogStats").textContent = `${venuesData.total ?? 0} venues · ${activitiesData.total ?? 0} activities · ${eventsData.total ?? 0} upcoming events${mlLabel}`;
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
    applyProfileToSidebar(profile);
    showToast(`Loaded profile for ${profile.id}`);
    await fetchRecommendations();
  } catch (err) {
    showToast(`Could not load profile: ${err.message}`);
  }
}

async function savePreferences() {
  const userId = getActiveUserId();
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
    username: state.currentUser?.username || userId,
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

function buildTrustBadge(item) {
  const status = item.verificationStatus;
  if (status === "ConfirmedTicketed" || status === "VerifiedOrganiser") {
    return `<span class="badge badge-verified" title="Verified via ${escapeHtml(item.sourceName ?? "organiser/ticketing")}">✓ Verified</span>`;
  }
  if (status === "OfficialListing") {
    return `<span class="badge badge-official" title="Listed by ${escapeHtml(item.sourceName ?? "official source")}">Official</span>`;
  }
  if (status === "ScheduledRecurring") {
    return `<span class="badge badge-recurring" title="Recurring club/community schedule — check Facebook or organiser link before travelling">↻ Check Facebook/Link</span>`;
  }
  return `<span class="badge badge-unverified" title="Unverified listing — confirm before travelling">Unverified</span>`;
}

function buildItemCard(item, meta = {}) {
  const isEvent = item.type === "Event";
  const isActivity = item.type === "Activity";
  const card = document.createElement("article");
  card.className = "card";

  const { text: descText, url: infoUrl } = parseDescriptionAndLink(item.description);

  const tagsHtml = (item.tags ?? []).slice(0, 6)
    .map((t) => `<span class="tag">${escapeHtml(t)}</span>`)
    .join("");

  const eventBanner = isEvent && item.eventStart
    ? `<div class="event-date">📅 ${escapeHtml(formatEventDate(item.eventStart, item.eventEnd))}</div>`
    : "";

  const distBadge = meta.distanceKm !== undefined && meta.distanceKm !== null
    ? `<span class="badge badge-distance">${meta.distanceKm} km</span>`
    : "";

  const travelBadge = meta.estimatedTravelMinutes !== undefined && meta.estimatedTravelMinutes !== null
    ? `<span class="badge travel-badge">~${meta.estimatedTravelMinutes} min ${escapeHtml((meta.travelMode ?? state.travelMode).toLowerCase())}</span>`
    : "";

  const sourceBadge = meta.source
    ? `<span class="badge badge-source">${escapeHtml(meta.source)}</span>`
    : "";

  const scoreLabel = meta.userRating !== undefined
    ? `<span class="score-text">Your rating: ${meta.userRating}/5 ★</span>`
    : meta.score !== undefined
      ? `<span class="score-text">Score ${Number(meta.score).toFixed(2)}</span>`
      : `<span class="score-text">${escapeHtml(item.priceTier)}</span>`;

  const linkHtml = infoUrl
    ? `<a class="info-link" href="${escapeHtml(infoUrl)}" target="_blank" rel="noopener noreferrer">More info / Tickets ↗</a>`
    : "";

  const reasonsHtml = meta.reasons && meta.reasons.length
    ? `<ul class="reasons-list">${meta.reasons.map((r) => `<li>${escapeHtml(r)}</li>`).join("")}</ul>`
    : "";

  const typeBadgeClass = isEvent
    ? "badge-event"
    : isActivity
      ? "badge-activity"
      : "badge-restaurant";

  const trustBadge = buildTrustBadge(item);
  const verifyActionsHtml = `
    <button type="button" class="confirm-item-btn" title="Confirm this place or event is happening">✓</button>
    <button type="button" class="report-closed-btn" title="Report as cancelled, not happening, or closed">Report</button>
  `;

  const initialLit = meta.userRating ? Math.round(meta.userRating) : 0;

  card.innerHTML = `
    <div class="card-badges">
      <span class="badge ${typeBadgeClass}">${escapeHtml(formatItemType(item.type))}</span>
      <span class="badge badge-category">${escapeHtml(item.category)}</span>
      ${trustBadge}
      ${sourceBadge}
      ${travelBadge}
      ${distBadge}
    </div>
    <h3>${escapeHtml(item.name)}</h3>
    ${eventBanner}
    ${reasonsHtml}
    ${descText ? `<p class="card-desc">${escapeHtml(descText)}</p>` : ""}
    ${linkHtml}
    ${tagsHtml ? `<div class="tag-row">${tagsHtml}</div>` : ""}
    <div class="card-footer">
      ${scoreLabel}
      <div class="card-footer-actions">
        ${verifyActionsHtml}
        <div class="stars" title="Rate this item (1–5)">
          ${[1, 2, 3, 4, 5].map((n) => `<button type="button" class="star-btn ${n <= initialLit ? "lit" : ""}" data-score="${n}" aria-label="Rate ${n} stars">★</button>`).join("")}
        </div>
      </div>
    </div>
  `;

  const confirmBtn = card.querySelector(".confirm-item-btn");
  if (confirmBtn) {
    confirmBtn.addEventListener("click", () => submitItemReport(item.id, item.name, "ConfirmedHappening"));
  }
  const reportBtn = card.querySelector(".report-closed-btn");
  if (reportBtn) {
    reportBtn.addEventListener("click", () => promptItemReport(item.id, item.name, isEvent));
  }

  const starButtons = card.querySelectorAll(".star-btn");
  starButtons.forEach((btn) => {
    btn.addEventListener("mouseenter", () => {
      const val = Number(btn.dataset.score);
      starButtons.forEach((b) => b.classList.toggle("lit", Number(b.dataset.score) <= val));
    });
    btn.addEventListener("click", () => rateItem(item.id, item.name, Number(btn.dataset.score)));
  });
  card.querySelector(".stars").addEventListener("mouseleave", () => {
    starButtons.forEach((b) => b.classList.toggle("lit", Number(b.dataset.score) <= initialLit));
  });

  return card;
}

function promptItemReport(itemId, itemName, isEvent) {
  const defaultChoice = isEvent ? "1" : "2";
  const choice = prompt(
    `Report an issue with "${itemName}":\n` +
    `1 = Not happening / Cancelled\n` +
    `2 = Permanently closed\n` +
    `3 = Wrong date or details\n\nEnter 1, 2, or 3:`,
    defaultChoice
  );
  if (!choice) return;
  const trimmed = choice.trim();
  const reportType = trimmed === "1"
    ? "NotHappening"
    : trimmed === "2"
      ? "PermanentlyClosed"
      : trimmed === "3"
        ? "WrongDetails"
        : null;
  if (!reportType) {
    showToast("Report cancelled — enter 1, 2, or 3");
    return;
  }
  submitItemReport(itemId, itemName, reportType);
}

async function submitItemReport(itemId, itemName, reportType) {
  const userId = getActiveUserId();
  try {
    const res = await fetch(`/items/${encodeURIComponent(itemId)}/reports`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ reportType, userId })
    });
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    const result = await res.json();
    if (reportType === "ConfirmedHappening") {
      showToast(`Confirmed "${itemName}" — trust boosted!`);
    } else if (result.autoDeactivated) {
      showToast(`Reported "${itemName}" (${reportType}) and removed it from results`);
    } else {
      showToast(`Reported "${itemName}" (${reportType}) — trust score lowered`);
    }
    await loadCatalogStats();
    await fetchRecommendations();
    if ($("tab-browse").classList.contains("active")) {
      await fetchBrowse();
    }
  } catch (err) {
    showToast(`Could not submit report: ${err.message}`);
  }
}

async function rateItem(itemId, itemName, score) {
  const userId = getActiveUserId();
  try {
    const res = await fetch("/rate", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ userId, itemId, score })
    });
    if (!res.ok) {
      const err = await res.json().catch(() => ({}));
      throw new Error(err.error || `HTTP ${res.status}`);
    }
    showToast(`Rated "${itemName}" ${score}/5 ★ — updating tastes & recommendations`);
    await fetchRecommendations();
    if ($("tab-ratings").classList.contains("active")) {
      await fetchMyRatings();
    }
  } catch (err) {
    showToast(`Rating failed: ${err.message}`);
  }
}

async function fetchRecommendations() {
  const userId = getActiveUserId();
  const n = $("recCountSelect").value;
  const { lat, lon, maxDistanceKm, maxTravelMinutes } = getLocationInputs();
  const params = new URLSearchParams({ n, travelMode: state.travelMode });
  if (state.recFilter) params.set("itemType", state.recFilter);
  if (state.thisWeekendOnly) params.set("thisWeekendOnly", "true");
  if ($("indoorOnlyToggle")?.checked) params.set("indoorOnly", "true");
  if ($("verifiedOnlyToggle")?.checked) params.set("verifiedOnly", "true");
  if ($("weatherAwareToggle")?.checked) params.set("weatherAware", "true");
  if (lat !== null && lon !== null) {
    params.set("lat", String(lat));
    params.set("lon", String(lon));
    params.set("maxDistanceKm", String(maxDistanceKm));
  }
  if (maxTravelMinutes) params.set("maxTravelMinutes", String(maxTravelMinutes));

  const grid = $("recsGrid");
  grid.innerHTML = `<div class="empty-state">Loading recommendations…</div>`;

  try {
    const res = await fetch(`/recommendations/${encodeURIComponent(userId)}?${params}`);
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    const data = await res.json();
    state.lastRecommendations = data;

    grid.innerHTML = "";
    if (!data.length) {
      grid.innerHTML = `<div class="empty-state">No recommendations matched this travel mode, radius, or filter. Try increasing distance/time or switching filters.</div>`;
    } else {
      for (const entry of data) {
        grid.appendChild(buildItemCard(entry.item, {
          score: entry.score,
          source: entry.source,
          distanceKm: entry.distanceKm,
          estimatedTravelMinutes: entry.estimatedTravelMinutes,
          travelMode: entry.travelMode,
          reasons: entry.reasons
        }));
      }
    }

    if ($("tab-map").classList.contains("active")) {
      renderMap();
    }
  } catch (err) {
    grid.innerHTML = `<div class="empty-state">Failed to load recommendations: ${escapeHtml(err.message)}</div>`;
  }
}

function renderMap() {
  const mapEl = $("iomMap");
  if (typeof L === "undefined") {
    mapEl.innerHTML = `<div class="empty-state" style="margin:20px;">Map tiles require an internet connection to load Leaflet + OpenStreetMap.</div>`;
    return;
  }

  const { lat, lon, maxDistanceKm } = getLocationInputs();
  const centerLat = lat ?? 54.1523;
  const centerLon = lon ?? -4.4861;

  if (!state.map) {
    state.map = L.map("iomMap").setView([centerLat, centerLon], 12);
    L.tileLayer("https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png", {
      maxZoom: 18,
      attribution: "&copy; OpenStreetMap contributors"
    }).addTo(state.map);
    state.mapLayer = L.layerGroup().addTo(state.map);
  } else {
    state.map.invalidateSize();
    state.mapLayer.clearLayers();
  }

  // Origin marker + radius circle
  L.circle([centerLat, centerLon], {
    radius: maxDistanceKm * 1000,
    color: "#0d9488",
    fillColor: "#0d9488",
    fillOpacity: 0.08,
    weight: 2
  }).addTo(state.mapLayer);

  L.circleMarker([centerLat, centerLon], {
    radius: 8,
    color: "#ffffff",
    weight: 2,
    fillColor: "#0f2942",
    fillOpacity: 1
  }).bindPopup("<strong>Your Starting Point</strong>").addTo(state.mapLayer);

  const bounds = [[centerLat, centerLon]];
  for (const entry of state.lastRecommendations) {
    const item = entry.item;
    if (!item.location) continue;
    const isEvent = item.type === "Event";
    const isActivity = item.type === "Activity";
    const pinColor = isEvent ? "#0d9488" : isActivity ? "#2563eb" : "#d97706";
    const { url } = parseDescriptionAndLink(item.description);
    const travelStr = entry.estimatedTravelMinutes != null
      ? ` · ~${entry.estimatedTravelMinutes} min ${(entry.travelMode ?? state.travelMode).toLowerCase()}`
      : "";
    const dateStr = isEvent && item.eventStart ? `<br/>📅 ${escapeHtml(formatEventDate(item.eventStart, item.eventEnd))}` : "";
    const linkStr = url ? `<br/><a href="${escapeHtml(url)}" target="_blank" rel="noopener">More info ↗</a>` : "";

    L.circleMarker([item.location.latitude, item.location.longitude], {
      radius: 8,
      color: "#ffffff",
      weight: 2,
      fillColor: pinColor,
      fillOpacity: 0.95
    })
      .bindPopup(`<strong>${escapeHtml(item.name)}</strong><br/>${escapeHtml(formatItemType(item.type))} · ${escapeHtml(item.category)}<br/>${entry.distanceKm ?? "?"} km${travelStr}${dateStr}${linkStr}`)
      .addTo(state.mapLayer);

    bounds.push([item.location.latitude, item.location.longitude]);
  }

  $("mapMeta").textContent = `Showing ${state.lastRecommendations.length} recommended pins within ${maxDistanceKm} km`;
  if (bounds.length > 1) {
    state.map.fitBounds(bounds, { padding: [36, 36], maxZoom: 14 });
  } else {
    state.map.setView([centerLat, centerLon], 12);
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
  const { lat, lon, maxDistanceKm } = getLocationInputs();

  if (search) {
    params.set("search", search);
    if (!upcomingOnly) {
      params.set("includePastEvents", "false");
    }
  }
  if (type) params.set("type", type);
  if (upcomingOnly) params.set("upcomingOnly", "true");
  if (lat !== null && lon !== null) {
    params.set("lat", String(lat));
    params.set("lon", String(lon));
    if (nearbyOnly) {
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

    const searchSummary = search ? ` for "${search}"` : "";
    $("browseMeta").textContent = `Showing ${page.items.length} of ${page.total} matching items${searchSummary}`;
    const currentPage = Math.floor(state.browseOffset / state.browseLimit) + 1;
    const totalPages = Math.max(1, Math.ceil(page.total / state.browseLimit));
    $("pageIndicator").textContent = `Page ${currentPage} of ${totalPages}`;
    $("prevPageBtn").disabled = state.browseOffset <= 0;
    $("nextPageBtn").disabled = state.browseOffset + state.browseLimit >= page.total;

    grid.innerHTML = "";
    if (!page.items.length) {
      grid.innerHTML = `<div class="empty-state">No items matched${search ? ` "${escapeHtml(search)}"` : " your search criteria"}. Try a broader keyword or uncheck distance/type filters.</div>`;
      return;
    }

    for (const item of page.items) {
      grid.appendChild(buildItemCard(item));
    }
  } catch (err) {
    grid.innerHTML = `<div class="empty-state">Browse failed: ${escapeHtml(err.message)}</div>`;
  }
}

function activateTab(tabName) {
  document.querySelectorAll(".tab").forEach((b) => {
    b.classList.toggle("active", b.dataset.tab === tabName);
  });
  document.querySelectorAll(".tab-panel").forEach((p) => {
    p.classList.toggle("active", p.id === `tab-${tabName}`);
  });
  if (tabName === "browse") fetchBrowse();
  if (tabName === "ratings") fetchMyRatings();
  if (tabName === "map") setTimeout(renderMap, 50);
}

async function fetchMyRatings() {
  const userId = getActiveUserId();
  const grid = $("ratingsGrid");
  grid.innerHTML = `<div class="empty-state">Loading your ratings…</div>`;

  try {
    const res = await fetch(`/users/${encodeURIComponent(userId)}/ratings`);
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    const ratings = await res.json();

    $("ratingsMeta").textContent = `${ratings.length} rated item(s) for ${userId} — your 4–5★ ratings boost similar venues & events automatically`;
    grid.innerHTML = "";

    if (!ratings.length) {
      grid.innerHTML = `<div class="empty-state">No ratings yet for ${escapeHtml(userId)}. Click the stars on any venue or event to teach Recs what you enjoy!</div>`;
      return;
    }

    for (const entry of ratings) {
      grid.appendChild(buildItemCard(entry.item, { userRating: entry.score }));
    }
  } catch (err) {
    grid.innerHTML = `<div class="empty-state">Failed to load ratings: ${escapeHtml(err.message)}</div>`;
  }
}

async function handleImportIcal() {
  const icsContent = $("icalTextInput").value.trim();
  if (!icsContent) {
    showToast("Upload a .ics file or paste calendar content first");
    return;
  }

  const { lat, lon } = getLocationInputs();
  const payload = {
    icsContent,
    category: $("icalCategory").value,
    defaultLocation: lat !== null && lon !== null ? { latitude: lat, longitude: lon } : null
  };

  try {
    const res = await fetch("/events/import-ical", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(payload)
    });
    if (!res.ok) {
      const err = await res.json().catch(() => ({}));
      throw new Error(err.error || `HTTP ${res.status}`);
    }
    const data = await res.json();
    showToast(`Imported ${data.importedCount} verified event(s)${data.skippedCancelledCount ? ` (${data.skippedCancelledCount} cancelled skipped)` : ""}!`);
    $("icalTextInput").value = "";
    $("icalFileInput").value = "";
    await loadCatalogStats();
    await fetchRecommendations();
  } catch (err) {
    showToast(`Import failed: ${err.message}`);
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
    loadCurrentWeather();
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

  $("maxMinutesSelect").addEventListener("change", fetchRecommendations);
  $("indoorOnlyToggle").addEventListener("change", fetchRecommendations);
  $("verifiedOnlyToggle").addEventListener("change", fetchRecommendations);
  $("weatherAwareToggle").addEventListener("change", fetchRecommendations);
  $("importIcalBtn").addEventListener("click", handleImportIcal);
  $("icalFileInput").addEventListener("change", async (e) => {
    const file = e.target.files?.[0];
    if (!file) return;
    $("icalTextInput").value = await file.text();
  });

  document.querySelectorAll("#travelModePills .mode-btn").forEach((btn) => {
    btn.addEventListener("click", () => {
      document.querySelectorAll("#travelModePills .mode-btn").forEach((b) => b.classList.remove("active"));
      btn.classList.add("active");
      state.travelMode = btn.dataset.mode;
      fetchRecommendations();
    });
  });

  $("savePrefsBtn").addEventListener("click", savePreferences);
  $("refreshRecsBtn").addEventListener("click", fetchRecommendations);
  $("loadUserBtn").addEventListener("click", loadUserProfile);
  $("personaPreset")?.addEventListener("change", (e) => {
    if (!e.target.value) return;
    $("userIdInput").value = e.target.value;
    loadUserProfile();
  });
  $("recCountSelect").addEventListener("change", fetchRecommendations);

  document.querySelectorAll(".tab").forEach((tabBtn) => {
    tabBtn.addEventListener("click", () => activateTab(tabBtn.dataset.tab));
  });

  document.querySelectorAll("#recFilters .pill").forEach((pill) => {
    pill.addEventListener("click", () => {
      document.querySelectorAll("#recFilters .pill").forEach((p) => p.classList.remove("active"));
      pill.classList.add("active");
      state.recFilter = pill.dataset.filter;
      state.thisWeekendOnly = pill.dataset.weekend === "true";
      fetchRecommendations();
    });
  });

  $("browseSearchBtn").addEventListener("click", () => { state.browseOffset = 0; fetchBrowse(); });
  $("browseSearch").addEventListener("keydown", (e) => {
    if (e.key === "Enter") { state.browseOffset = 0; fetchBrowse(); }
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

  $("openAuthBtn")?.addEventListener("click", () => openAuthModal("login"));
  $("closeAuthModalBtn")?.addEventListener("click", closeAuthModal);
  $("signOutBtn")?.addEventListener("click", handleLogout);
  $("loginForm")?.addEventListener("submit", handleLoginSubmit);
  $("registerForm")?.addEventListener("submit", handleRegisterSubmit);
  document.querySelectorAll(".modal-tab").forEach((btn) => {
    btn.addEventListener("click", () => setAuthModalMode(btn.dataset.authMode));
  });
  $("authModal")?.addEventListener("click", (e) => {
    if (e.target === $("authModal")) closeAuthModal();
  });
  document.addEventListener("keydown", (e) => {
    if (e.key === "Escape" && !$("authModal")?.classList.contains("hidden")) {
      closeAuthModal();
    }
  });
}

renderCategoryChips();
initDefaultEventTimes();
wireEvents();
loadCurrentWeather();
loadCatalogStats();
initAuthSession();
