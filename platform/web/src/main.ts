import { applyTheme, createRouter, html, initAppearance, initShell, need, openDialog, type Command, type Params } from "../sinapse/sinapse.js";
import { api, ApiError, hasApiKey, saveApiKey } from "./api.js";
import { append, button, empty, h, icon, mount, replace, type Icon } from "./dom.js";
import { count, time } from "./format.js";
import type { Live, Screen } from "./screen.js";
import type { Overview } from "./types.js";
import { eventsScreen } from "./views/events.js";
import { insightsScreen } from "./views/insights.js";
import { overviewScreen } from "./views/overview.js";
import { reportLinks, reportScreen } from "./views/reports.js";
import { ruleScreen, rulesScreen } from "./views/rules.js";
import { settingsLinks, settingsScreen } from "./views/settings.js";
import { tagsScreen } from "./views/tags.js";

const TICK = 1_000;
const STATUS_INTERVAL = 10_000;

interface NavItem {
  path: string;
  label: string;
  icon: Icon;
  keywords?: string;
}

const NAVIGATION: { title: string; items: NavItem[] }[] = [
  {
    title: "Ao vivo", items: [
      { path: "painel", label: "Painel", icon: "home", keywords: "início visão geral" },
      { path: "tags", label: "Tags presentes", icon: "tag", keywords: "epc gtin" },
      { path: "eventos", label: "Eventos", icon: "list", keywords: "log histórico" },
    ],
  },
  {
    title: "Análise", items: [
      { path: "insights", label: "Insights", icon: "bulb", keywords: "avisos alertas" },
      { path: "relatorios", label: "Relatórios", icon: "chart" },
    ],
  },
  {
    title: "Controle", items: [
      { path: "filtro", label: "Filtro de ignore", icon: "filter", keywords: "regras" },
      { path: "configuracoes", label: "Configurações", icon: "settings", keywords: "ajustes" },
    ],
  },
];

const view = need("#view");
let live: Live | null = null;
let lastRefresh = 0;
let lastStatus = 0;
let refreshing = false;
let askingKey = false;
let locked = false;

function show(screen: Screen): (view: HTMLElement, params: Params) => void {
  return (target, params) => {
    if (locked) {
      showLocked();
      return;
    }
    live = null;
    target.replaceChildren();
    live = screen(target, params);
    void update(true);
  };
}

/** Uma atualização por vez. Trocar de tela durante a carga dispara outra em seguida. */
async function update(force = false): Promise<void> {
  if (refreshing || locked) {
    return;
  }

  const current = live;
  const now = Date.now();
  const due = current !== null && (force || now - lastRefresh >= current.every);
  const statusDue = now - lastStatus >= STATUS_INTERVAL;

  if (!due && !statusDue) {
    return;
  }

  refreshing = true;
  try {
    await Promise.all([due ? current.refresh() : undefined, statusDue ? updateStatus() : undefined]);
    lastRefresh = due ? now : lastRefresh;
  } catch (error) {
    lastRefresh = now;
    if (error instanceof ApiError && error.status === 401) {
      void askForKey(hasApiKey() ? "Esta chave não foi aceita. Confira e tente de novo." : "Esta instalação só abre com a chave da API.");
    } else if (error instanceof ApiError) {
      setConnection("is-danger", "Erro na plataforma", error.message);
    } else {
      setConnection("is-danger", "Sem contato", "A plataforma não respondeu. Tentando de novo.");
    }
  } finally {
    refreshing = false;
  }

  if (live !== current) {
    await update(true);
  }
}

async function updateStatus(): Promise<void> {
  lastStatus = Date.now();
  const [overview, insights] = await Promise.all([api.overview(), api.insights()]);
  const active = insights.filter(insight => insight.status === "active").length;

  need("#site").textContent = overview.site;
  need("#nav [data-route=insights] em").textContent = active > 0 ? String(active) : "";
  setConnection("is-ok", "Ao vivo", `Atualizado às ${time(overview.now)}`);
  drawHealth(overview);
}

/** O que precisa estar de pé para tudo funcionar, à vista em qualquer tela. */
function drawHealth({ readers, delivery }: Overview): void {
  const online = readers.filter(reader => reader.state === "online").length;
  const readersState = readers.length === 0 ? "" : online === readers.length ? "is-ok" : "is-warn";
  const failing = delivery.consecutiveFailures > 0;

  mount(need("#health"), [online, readers.length, delivery.enabled, failing, delivery.pending], () => [
    healthRow("leitores", "Leitores", readers.length === 0 ? "nenhum" : `${online} de ${readers.length} no ar`, readersState),
    healthRow("entrega", "API externa", !delivery.enabled ? "desligada" : failing ? `${count(delivery.pending)} na fila` : "em dia",
      !delivery.enabled ? "" : failing ? "is-danger" : "is-ok"),
  ]);
}

function healthRow(path: string, label: string, value: string, state: string): HTMLElement {
  return h("a", { href: `#/configuracoes/${path}`, "data-key": `health-${path}` },
    h("span", { class: `state-dot ${state}` }), h("span", { class: "grow" }, label), h("span", { class: "health-value" }, value));
}

function setConnection(state: string, label: string, detail: string): void {
  const element = need("#connection");
  need(".state-dot", element).className = `state-dot ${state}`;
  need(".live-text", element).textContent = label;
  element.title = detail;
}

async function askForKey(reason: string): Promise<void> {
  if (askingKey) {
    return;
  }
  askingKey = true;

  const key = await openDialog<string>({
    title: "Chave da API",
    body: html`<p class="dialog-text">${reason}</p>
      <div class="field"><label for="api-key">Chave</label><input id="api-key" type="password" autocomplete="current-password" /></div>
      <p class="small muted">Fica guardada só nesta aba do navegador.</p>`,
    actions: [
      { label: "Cancelar", value: null },
      { label: "Entrar", primary: true, collect: dialog => need<HTMLInputElement>("#api-key", dialog).value.trim() },
    ],
    onOpen: dialog => need("#api-key", dialog).focus(),
  });

  askingKey = false;
  locked = !key;
  if (key) {
    saveApiKey(key);
    location.reload();
  } else {
    setConnection("is-warn", "Acesso protegido", "Informe a chave da API para continuar.");
    showLocked();
  }
}

function showLocked(): void {
  view.replaceChildren(h("div", { class: "page" },
    empty("settings", "O painel precisa da chave da API", "Ela é a mesma de Platform:Api:Key, no arquivo de configuração.",
      button("Informar a chave", () => void askForKey("Informe a chave da API para continuar."), { class: "btn btn-primary" }))));
}

function navLink({ path, label, icon: name }: NavItem): HTMLElement {
  return h("a", { href: `#/${path}`, "data-route": path },
    h("span", { class: "nav-icon" }, icon(name)), h("span", { class: "nav-label" }, label), path === "insights" && h("em", {}));
}

function commands(go: (path: string) => void): Command[] {
  const command = (group: string, path: string, label: string, name: string, keywords?: string): Command =>
    ({ group, label, icon: name, keywords, run: () => go(path) });

  return [
    ...NAVIGATION.flatMap(group => group.items).map(item => command("Telas", `/${item.path}`, item.label,
      item.icon === "chart" ? "graph" : item.icon === "tag" ? "grid" : item.icon, item.keywords)),
    command("Ações", "/filtro/nova", "Nova regra do filtro", "plus", "ignorar tag"),
    { group: "Ações", label: "Alternar tema claro e escuro", icon: "sun", keywords: "aparência", run: toggleTheme },
    ...reportLinks.map(report => command("Relatórios", `/relatorios/${report.path}`, `Relatório: ${report.label}`, "graph")),
    ...settingsLinks.map(section => command("Configurações", `/configuracoes/${section.path}`, `Configurar: ${section.label}`, "settings", section.keywords)),
  ];
}

function toggleTheme(): void {
  applyTheme(document.documentElement.dataset["theme"] === "light" ? "dark" : "light");
}

/** O botão mostra para onde vai, e acompanha a troca feita em Configurações ou na paleta. */
function setupThemeButton(): void {
  const toggle = need("#toggle-theme");
  const draw = () => {
    const light = document.documentElement.dataset["theme"] === "light";
    toggle.title = light ? "Usar o tema escuro" : "Usar o tema claro";
    toggle.setAttribute("aria-label", toggle.title);
    replace(toggle, [icon(light ? "moon" : "sun")]);
  };
  draw();
  toggle.addEventListener("click", toggleTheme);
  new MutationObserver(draw).observe(document.documentElement, { attributeFilter: ["data-theme"] });
}

/** No celular o menu é uma gaveta: tocar fora ou Esc fecha. A tecla / leva à busca da tela. */
function setupShortcuts(): void {
  const layout = need("#layout");
  const close = () => layout.classList.remove("is-peek");

  need("#stage").addEventListener("click", event => {
    if (layout.classList.contains("is-peek") && !need("#toggle-sidebar").contains(event.target as Node)) {
      event.preventDefault();
      close();
    }
  }, true);

  window.addEventListener("keydown", event => {
    if (event.key === "Escape") {
      close();
    }
    const typing = event.target instanceof Element && event.target.closest("input, textarea, select, dialog, .palette");
    const search = view.querySelector<HTMLInputElement>("input[type=search]");
    if (event.key === "/" && !typing && !event.ctrlKey && !event.metaKey && !event.altKey && search) {
      event.preventDefault();
      search.focus();
      search.select();
    }
  });
}

function setup(): void {
  initAppearance();
  append(need("#toggle-sidebar"), [icon("sidebar")]);
  append(need(".command-icon"), [icon("search")]);
  replace(need("#quick-add"), [icon("plus"), h("span", { class: "quick-label" }, "Nova regra")]);
  need("#nav").append(...NAVIGATION.map(({ title, items }) =>
    h("div", { class: "nav-group", role: "group", "aria-label": title }, h("span", { class: "nav-title", "aria-hidden": "true" }, title), ...items.map(navLink))));
  setupThemeButton();
  setupShortcuts();

  const router = createRouter(view, {
    "/": show(overviewScreen),
    "/painel": show(overviewScreen),
    "/insights": show(insightsScreen),
    "/relatorios": show(reportScreen),
    "/relatorios/:nome": show(reportScreen),
    "/tags": show(tagsScreen),
    "/eventos": show(eventsScreen),
    "/filtro": show(rulesScreen),
    "/filtro/:id": show(ruleScreen),
    "/configuracoes": show(settingsScreen),
    "/configuracoes/:secao": show(settingsScreen),
  }, { notFound: () => router.go("/painel") });

  initShell({ commands: commands(router.go) });
  if (!location.hash) {
    location.replace("#/painel");
  }
  router.start();

  window.setInterval(() => {
    if (!document.hidden) {
      void update();
    }
  }, TICK);
}

setup();
