import { api, ApiError, saveApiKey } from "./api.js";
import { byId } from "./dom.js";
import { plural, time } from "./format.js";
import { renderOverview } from "./views/overview.js";
import { renderRules, setupRules } from "./views/rules.js";
import { renderEvents, renderTags, selectedEventType, setupEvents, setupTags } from "./views/tags.js";

const REFRESH_INTERVAL = 3000;
const VIEWS = ["visao-geral", "filtro", "tags", "eventos"] as const;
type View = (typeof VIEWS)[number];

let refreshing = false;
let refreshAgain = false;

function currentView(): View {
  const hash = location.hash.slice(1);
  return VIEWS.find(view => view === hash) ?? "visao-geral";
}

function showCurrentView(): void {
  const current = currentView();
  for (const view of VIEWS) {
    byId(`view-${view}`).hidden = view !== current;
    const link = document.querySelector(`nav a[href="#${view}"]`);
    if (view === current) {
      link?.setAttribute("aria-current", "page");
    } else {
      link?.removeAttribute("aria-current");
    }
  }
}

async function loadView(view: View): Promise<void> {
  switch (view) {
    case "visao-geral": {
      const [overview, insights, analytics] = await Promise.all([api.overview(), api.insights(), api.analytics(24)]);
      byId("site").textContent = overview.site;
      renderOverview(overview, insights, analytics, refresh);
      break;
    }
    case "filtro": {
      const [rules, overview] = await Promise.all([api.rules(), api.overview()]);
      renderRules(rules, overview.readers);
      break;
    }
    case "tags":
      renderTags(await api.tags());
      break;
    case "eventos": {
      const page = await api.events(selectedEventType());
      renderEvents(page.events);
      byId("event-count").textContent = page.hasMore ? "Mostrando os 100 mais recentes" : plural(page.events.length, "evento", "eventos");
      break;
    }
  }
}

function refresh(): void {
  void update();
}

/** Nunca há duas atualizações ao mesmo tempo; um pedido durante a carga é atendido em seguida. */
async function update(): Promise<void> {
  if (refreshing) {
    refreshAgain = true;
    return;
  }

  refreshing = true;
  try {
    await loadView(currentView());
    setConnection(`Atualizado às ${time(new Date().toISOString())}`, false);
  } catch (error) {
    if (error instanceof ApiError && error.status === 401) {
      askForKey(error.message);
    } else {
      setConnection("Sem contato com a plataforma. Tentando de novo.", true);
    }
  } finally {
    refreshing = false;
  }

  if (refreshAgain) {
    refreshAgain = false;
    refresh();
  }
}

function setConnection(message: string, failed: boolean): void {
  const element = byId("connection");
  element.textContent = message;
  element.classList.toggle("failed", failed);
}

function askForKey(reason: string): void {
  const dialog = byId<HTMLDialogElement>("key-dialog");
  if (!dialog.open) {
    byId("key-reason").textContent = reason;
    dialog.showModal();
  }
}

function setupKeyDialog(): void {
  byId("key-form").addEventListener("submit", event => {
    event.preventDefault();
    saveApiKey(byId<HTMLInputElement>("key-input").value.trim());
    byId<HTMLDialogElement>("key-dialog").close();
    refresh();
  });
}

setupKeyDialog();
setupRules(refresh);
setupTags();
setupEvents(refresh);
showCurrentView();
refresh();

window.addEventListener("hashchange", () => {
  showCurrentView();
  refresh();
});
window.setInterval(() => {
  if (!document.hidden) {
    refresh();
  }
}, REFRESH_INTERVAL);
